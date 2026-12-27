using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Agni.Core;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Refinement;

internal static class ModuleCommandTests
{
    private static readonly string Intent = new string('/', 2) + " Returns the given nonnegative amount.\n";

    private static readonly string Dependency = Intent + """
        pub fn get_value(n: Int) -> Int
            requires n >= 0
            ensures result >= 0
        {
            return n
        }

        test "dependency test" {
            assert false
        }
        """;

    private const string Entry = """
        use values

        fn from_module() -> Int
            ensures result >= 0
        {
            return values.get_value(7)
        }

        fn main() {
            print("{from_module()}")
        }

        test "entry test" {
            assert from_module() == 7
        }
        """;

    [Test]
    private static Task Commands_follow_modules_and_keep_file_ownership(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("check and diagnose the dependency", DependencyDiagnosticsAsync),
                ("verify every file using the callee promise", VerifyPromisesAsync),
                ("report the caller and the promise files", BrokenCallAsync),
                ("list only the entry sheet", ContractSheetAsync),
                ("lock separate baselines", BaselinesAsync),
                ("format only the entry", FormatAsync),
                ("edit the entry", EditAsync),
                ("run the entry tests and the used files' tests", TestAsync),
                ("build and run agree with the interpreter", RunAsync),
                ("explain a line in the imported module within the whole program", ExplainModuleLineAsync),
                ("a bare explain id is found in the imported module", ExplainBareIdAsync),
            ], cancellationToken);

    private static async Task ExplainModuleLineAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", Entry.Replace("values.get_value(7)", "values.get_value(-1)", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "explain", "values.agni:3").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        const string ImportedGoal = "values.agni:3:5 [values.get_value]\n  Goal: requires n >= 0\n";
        Check.True(result.Output.StartsWith(ImportedGoal + "  Verification entry: app.agni\n", StringComparison.Ordinal), result.Output);
        Check.DoesNotContain("Verdict: no caller yet", result.Output);
        Check.Contains("Verdict: Broken", result.Output);
        Check.Equal(1, result.Output.Split('\n').Count(static line => line.StartsWith("  Goal:", StringComparison.Ordinal)), result.Output);

        ProcessResult standalone = await kit.AgniAsync(cancellationToken, "explain", "values.agni:get_value").ConfigureAwait(false);
        Check.Equal(0, standalone.ExitCode, standalone.Output + standalone.Error);
        Check.Contains("Verdict: no caller yet", standalone.Output);
        Check.DoesNotContain("Verification entry:", standalone.Output);

        result = await kit.AgniAsync(cancellationToken, "explain", "app.agni:4", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement goal = json.RootElement.GetProperty("goals").EnumerateArray().Single();
        Check.Equal("app.agni", FileOf(goal));
        Check.Equal(4, goal.GetProperty("line").GetInt32());
        Check.Equal("ensures", goal.GetProperty("kind").GetString());
    }

    private static async Task ExplainBareIdAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult verified = await kit.AgniAsync(cancellationToken, "verify", "app.agni", "--json").ConfigureAwait(false);
        using JsonDocument report = JsonDocument.Parse(verified.Output);
        JsonElement original = report.RootElement.GetProperty("promises").EnumerateArray().First(p => FileOf(p) == "values.agni");
        string id = original.GetProperty("id").GetString()!;
        ProcessResult result = await kit.AgniAsync(cancellationToken, "explain", id, "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        using JsonDocument explained = JsonDocument.Parse(result.Output);
        JsonElement[] goals = [.. explained.RootElement.GetProperty("goals").EnumerateArray()];
        Check.Equal(2, goals.Length, result.Output);
        Check.True(goals.All(g => FileOf(g) == "values.agni" && g.GetProperty("id").GetString() == id), result.Output);
        Check.Equal(original.GetProperty("verdict").GetString(), goals[0].GetProperty("verdict").GetString());
    }

    private static async Task DependencyDiagnosticsAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("values.agni", Intent + "pub fn get_value(n: Int) -> Int {\n    return \"wrong\"\n}\n", cancellationToken).ConfigureAwait(false);
        foreach (string command in (string[])["check", "build", "run", "test", "verify", "contracts"])
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command, "app.agni", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, command + " " + result.Error);
            using JsonDocument json = JsonDocument.Parse(result.Output);
            JsonElement[] diagnostics = [.. json.RootElement.GetProperty("diagnostics").EnumerateArray()];
            Check.Equal(1, diagnostics.Length, command);
            Check.Equal("values.agni", FileOf(diagnostics[0]), command);
        }
    }

    private static async Task VerifyPromisesAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "app.agni", "--json", "--all-proved").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement[] promises = [.. json.RootElement.GetProperty("promises").EnumerateArray()];
        Check.Equal(3, promises.Length);
        Check.True(promises.Select(FileOf).SequenceEqual(["app.agni", "values.agni", "values.agni"]), "promises in file order");
        Check.True(promises.All(p => p.GetProperty("verdict").GetString() == "Proved"), "all three promises proved");
        Check.Equal(4, promises[0].GetProperty("line").GetInt32());
        Check.Equal(3, promises[1].GetProperty("line").GetInt32());

        result = await kit.AgniAsync(cancellationToken, "verify", "app.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error);
        Check.True(result.Output.IndexOf("app.agni:", StringComparison.Ordinal)
            < result.Output.IndexOf("values.agni:", StringComparison.Ordinal), result.Output);
    }

    private static async Task BrokenCallAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", Entry.Replace("values.get_value(7)", "values.get_value(-1)", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "app.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Output + result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement requires = json.RootElement.GetProperty("promises").EnumerateArray()
            .Single(p => p.GetProperty("kind").GetString() == "requires");
        Check.Equal("values.agni", FileOf(requires));
        Check.Equal("Broken", requires.GetProperty("verdict").GetString());
        Check.Equal("app.agni", FileOf(requires.GetProperty("counterexample")));

        await kit.WriteAsync("app.agni", Entry, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("values.agni", Dependency.Replace("return n", "return -1", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        result = await kit.AgniAsync(cancellationToken, "verify", "app.agni", "--compiled", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Output + result.Error);
        using JsonDocument compiled = JsonDocument.Parse(result.Output);
        JsonElement ensures = compiled.RootElement.GetProperty("promises").EnumerateArray()
            .Single(p => FileOf(p) == "values.agni" && p.GetProperty("kind").GetString() == "ensures");
        Check.Equal("Broken", ensures.GetProperty("verdict").GetString());
    }

    private static async Task ContractSheetAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "app.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement[] functions = [.. json.RootElement.GetProperty("functions").EnumerateArray()];
        Check.True(functions.Select(f => f.GetProperty("name").GetString()).SequenceEqual(["from_module", "main"]), result.Output);
        Check.Equal("app.agni", FileOf(functions[0]));
        Check.Equal("Proved", functions[0].GetProperty("promises")[0].GetProperty("verdict").GetString());

        await kit.WriteAsync("values.agni", "pub type Positive = Int where value > 0\n" + Dependency, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", Entry + "\n\nfn keep(n: values.Positive) -> values.Positive {\n    return n\n}\n", cancellationToken).ConfigureAwait(false);
        result = await kit.AgniAsync(cancellationToken, "contracts", "app.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        using JsonDocument withRange = JsonDocument.Parse(result.Output);
        JsonElement rule = withRange.RootElement.GetProperty("typeFacts").EnumerateArray().Single();
        Check.Equal("values.Positive", rule.GetProperty("name").GetString());
        Check.Contains("value > 0", rule.GetProperty("text").GetString()!);
    }

    private static async Task BaselinesAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", "values.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
        string baseline = Path.Combine(kit.Folder, "values.baseline.json");
        string previous = await File.ReadAllTextAsync(baseline, cancellationToken).ConfigureAwait(false);
        approved = await kit.AgniAsync(cancellationToken, "contracts", "app.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
        Check.True(File.Exists(Path.Combine(kit.Folder, "app.baseline.json")), "entry baseline created");
        Check.Equal(previous, await File.ReadAllTextAsync(baseline, cancellationToken).ConfigureAwait(false));

        await kit.WriteAsync("values.agni", Dependency.Replace("ensures result >= 0", "ensures result == n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        foreach (string command in (string[])["check", "build", "run"])
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command, "app.agni", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, result.Output + result.Error);
            using JsonDocument json = JsonDocument.Parse(result.Output);
            Check.True(json.RootElement.GetProperty("diagnostics").EnumerateArray().Any(d => FileOf(d) == "values.agni"), result.Output);
        }
    }

    private static async Task FormatAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        string unformatted = Entry.Replace("fn main()", "fn    main()", StringComparison.Ordinal);
        await kit.WriteAsync("app.agni", unformatted, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "app.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error);
        Check.Contains("fn main()", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "app.agni"), cancellationToken).ConfigureAwait(false));
        Check.Equal(Dependency, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "values.agni"), cancellationToken).ConfigureAwait(false));
        await kit.WriteAsync("values.agni", Intent + "pub fn get_value(n: Int) -> Int {\n    return \"wrong\"\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "fmt", "app.agni").ConfigureAwait(false);
        Check.Equal(0, again.ExitCode, again.Error);
        Check.Equal(string.Empty, again.Error);
    }

    private static async Task EditAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult added = await kit.AgniAsync(cancellationToken, "edit", "app.agni", "add-line", "--fn", "from_module", "--text", "ensures result == result").ConfigureAwait(false);
        Check.Equal(0, added.ExitCode, added.Error);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "edit", "app.agni", "replace-body", "--fn", "from_module", "--text", "{ return values.missing(7) }").ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, refused.Output);
        Check.Contains("AGNI3383", refused.Error);
    }

    private static async Task TestAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Output + result.Error);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement[] tests = [.. json.RootElement.GetProperty("tests").EnumerateArray()];
        Check.Equal(2, tests.Length, result.Output);
        Check.Equal("entry test", tests[0].GetProperty("name").GetString());
        Check.Equal("app.agni", FileOf(tests[0]));
        Check.Equal("passed", tests[0].GetProperty("outcome").GetString());
        Check.Equal("dependency test", tests[1].GetProperty("name").GetString());
        Check.Equal("values.agni", FileOf(tests[1]));
        Check.Equal("failed", tests[1].GetProperty("outcome").GetString());
    }

    private static async Task RunAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        CheckedProgram checkedProgram = await ProgramLoader.LoadAsync(Path.Combine(kit.Folder, "app.agni"), cancellationToken).ConfigureAwait(false);
        using var interpreted = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        CoreRunResult reference = await CoreInterpreter.RunMainAsync(CoreLowering.Lower(checkedProgram), interpreted, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, reference.Outcome);
        ProcessResult compiled = await kit.AgniAsync(cancellationToken, "run", "app.agni").ConfigureAwait(false);
        Check.Equal(0, compiled.ExitCode, compiled.Output + compiled.Error);
        Check.Equal(interpreted.ToString().ReplaceLineEndings("\n"), compiled.Output);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "app.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, built.Error);
        using var assembly = new PEReader(File.OpenRead(Path.Combine(kit.Folder, "bin", "app.dll")));
        MetadataReader metadata = assembly.GetMetadataReader();
        string[] types = [.. metadata.TypeDefinitions.Select(handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name))];
        Check.SameItems(["<Module>", "app", "values"], types, "one class per source file");
    }

    private static async Task<CliKit> OpenAsync(CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open("module-commands");
        try
        {
            await kit.WriteAsync("app.agni", Entry, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("values.agni", Dependency, cancellationToken).ConfigureAwait(false);
            return kit;
        }
        catch
        {
            kit.Dispose();
            throw;
        }
    }

    private static string FileOf(JsonElement item) => Path.GetFileName(item.GetProperty("file").GetString())!;
}
