using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Refinement;

internal static class ModuleRunTests
{
    private static readonly string Note = new string('/', 2) + " Does its part.\n";

    [Test]
    private static Task Modules_run_and_build_together(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("same function names and private calls", token => RunAsync(
                    "use price\nfn total() -> Int { return 2 }\nfn main() { print(\"{total()} {price.total(1)}\") }",
                    [("price", "fn unit() -> Int { return 5 }\npub fn total(n: Int) -> Int\n requires n > 0\n{\n return unit()\n}")],
                    "2 5\n", token)),
                ("shared transitive dependency", token => RunAsync(
                    "use price\nuse rates\nfn main() { print(\"{price.total() + rates.rate()}\") }",
                    [("price", "use rates\npub fn total() -> Int { return rates.rate() * 2 }"),
                     ("rates", "pub fn rate() -> Int { return 3 }")],
                    "9\n", token)),
                ("two records with the same name", token => RunAsync(
                    "use price\nuse stock\nfn main() {\n let item: price.Item = price.Item(cents: 5)\n let other: stock.Item = stock.Item(name: \"tea\")\n print(\"{item} {other}\")\n}",
                    [("price", "pub record Item { cents: Int }"), ("stock", "pub record Item { name: Text }")],
                    "Item(cents: 5) Item(name: \"tea\")\n", token)),
                ("qualified choice cases", token => RunAsync(
                    "use price\nfn main() {\n let found: price.Answer = price.Found(cents: 10)\n let spare: price.Answer = price.SoldOut\n print(\"{found} {spare}\")\n}",
                    [("price", "pub choice Answer {\n Found(cents: Int)\n SoldOut\n}")],
                    "Found(cents: 10) SoldOut\n", token)),
                ("a record provides an interface of another file", token => RunAsync(
                    "use price\nrecord Mug: price.Priced {\n size: Int\n fn cents() -> Int\n  ensures result >= 0\n {\n  return 250\n }\n}\nfn main() { print(\"{price.total(Mug(size: 1))}\") }",
                    [("price", "pub interface Priced {\n " + new string('/', 2) + " Gives the price in cents.\n fn cents() -> Int\n  ensures result >= 0\n}\npub fn total(p: Priced) -> Int\n ensures result >= 0\n{\n return p.cents()\n}")],
                    "250\n", token)),
                ("qualified range checks", token => RunAsync(
                    "use price\nfn main() {\n let a = price.Positive.from(5)\n let b = price.Positive.from(0)\n print(\"{a}\")\n print(\"{b}\")\n}",
                    [("price", "pub type Positive = Int where value > 0")],
                    "Ok(5)\nErr(\"the value does not fit Positive where value > 0\")\n", token)),
                ("a promise stop uses the dependency source", token => RunAsync(
                    "use price\nfn main() { print(\"{price.total(2)}\") }",
                    [("price", "pub fn total(n: Int) -> Int\n ensures result > n\n{\n return n\n}")],
                    "", token, stopIn: "price.agni")),
                ("assembly follows the file with main", token => RunAsync(
                    "use orders\npub fn reference() -> Int { return 1 }",
                    [("orders", "fn main() { print(\"in orders\") }")],
                    "in orders\n", token, assembly: "orders")),
                ("a disagreeing twin is never called at runtime", token => RunAsync(
                    "use fast\nfn main() { print(\"{fast.answer()}\") }",
                    [("fast", "refines simple\npub fn answer() -> Int { return 3 }"),
                     ("simple", "pub fn answer() -> Int { return 9 }")],
                    "3\n", token)),
                ("record functions and interface members across modules", token => RunAsync(
                    "use shapes\nfn main() {\n let g = shapes.Gift(label: \"card\")\n var w = shapes.Wallet(balance: 10)\n mut w.spend(3)\n"
                    + " var total = shapes.price_of(g)\n for _ in 0..3 {\n  total += 1\n }\n print(\"{total} {g.size()} {w.balance}\")\n}",
                    [("shapes", "pub interface Priced {\n" + Note + " fn price() -> Int\n  ensures result >= 0\n}\n"
                        + "pub record Gift: Priced {\n label: Text\n fn price() -> Int {\n  return 3\n }\n" + Note + " pub fn size() -> Int {\n  return 1\n }\n}\n"
                        + "pub record Wallet {\n balance: Int\n" + Note + " pub mut fn spend(n: Int) {\n  balance = balance - n\n }\n}\n"
                        + Note + "pub fn price_of(p: Priced) -> Int\n ensures result >= 0\n{\n return p.price()\n}")],
                    "6 1 7\n", token)),
                ("an interface promise broken in another module still stops the program", async token =>
                {
                    using CliKit kit = CliKit.Open("module-promise");
                    await WriteAsync(kit, "use shapes\nfn main() {\n let g = shapes.Gift(label: \"card\")\n print(\"{shapes.price_of(g)}\")\n}",
                        [("shapes", "pub interface Priced {\n" + Note + " fn price() -> Int\n  ensures result >= 0\n}\n"
                            + "pub record Gift: Priced {\n label: Text\n fn price() -> Int {\n  return -1\n }\n}\n"
                            + "pub fn price_of(p: Priced) -> Int {\n return p.price()\n}")], token).ConfigureAwait(false);
                    ProcessResult verify = await kit.AgniAsync(token, "verify", "app.agni").ConfigureAwait(false);
                    Check.Equal(1, verify.ExitCode, verify.Output + verify.Error);
                    Check.Contains("Broken", verify.Output);
                    ProcessResult run = await kit.AgniAsync(token, "run", "app.agni").ConfigureAwait(false);
                    Check.True(run.ExitCode != 0, "the broken promise stops the program: " + run.Output + run.Error);
                    Check.Contains("ensures result >= 0", run.Error);
                    Check.DoesNotContain("internal error", run.Error);
                }),
                ("kit refinement example", KitExampleAsync),
                ("library assembly follows the starting file", BuildLibraryAsync),
            ],
            cancellationToken);

    private static async Task KitExampleAsync(CancellationToken cancellationToken)
    {
        string folder = Path.Combine(Repo.Root, "skills", "agni", "examples", "refinement");
        string app = await File.ReadAllTextAsync(Path.Combine(folder, "app.agni"), cancellationToken).ConfigureAwait(false);
        string fast = await File.ReadAllTextAsync(Path.Combine(folder, "fast_sum.agni"), cancellationToken).ConfigureAwait(false);
        string simple = await File.ReadAllTextAsync(Path.Combine(folder, "simple_sum.agni"), cancellationToken).ConfigureAwait(false);
        string output = await File.ReadAllTextAsync(Path.Combine(folder, "app.out"), cancellationToken).ConfigureAwait(false);
        await RunAsync(app, [("fast_sum", fast), ("simple_sum", simple)], output, cancellationToken).ConfigureAwait(false);
    }

    private static async Task RunAsync(string entry, (string Module, string Source)[] imports, string expected,
        CancellationToken cancellationToken, string assembly = "app", string? stopIn = null)
    {
        using CliKit kit = CliKit.Open("module-run");
        string path = await WriteAsync(kit, entry, imports, cancellationToken).ConfigureAwait(false);
        CheckedProgram checkedProgram = await ProgramLoader.LoadAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(!checkedProgram.HasErrors, DiagnosticText.Format(checkedProgram.AllDiagnostics));
        CoreProgram core = CoreLowering.Lower(checkedProgram);
        Check.Equal(assembly + ".main", core.Main!.Name);
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        CoreRunResult interpreted = await CoreInterpreter.RunMainAsync(core, output, limits: null, cancellationToken).ConfigureAwait(false);

        if (stopIn is not null)
        {
            ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", stopIn, "--approve").ConfigureAwait(false);
            Check.Equal(0, approval.ExitCode, approval.Error);
        }

        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", "app.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, build.ExitCode, build.Error);
        string dll = CheckAssembly(kit, assembly, ["app", .. imports.Select(i => i.Module)], hasMain: true);
        ProcessResult compiled = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [dll], kit.Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        string actual = compiled.Output.ReplaceLineEndings("\n");
        Check.Equal(interpreted.ExitCode, compiled.ExitCode, compiled.Error);
        Check.Equal(output.ToString().ReplaceLineEndings("\n"), actual);
        Check.Equal(expected, actual);

        if (stopIn is null)
        {
            Check.Equal(CoreRunOutcome.Finished, interpreted.Outcome);
            Check.Equal(string.Empty, compiled.Error);
        }
        else
        {
            Check.Equal(CoreRunOutcome.Stopped, interpreted.Outcome);
            Check.Contains(stopIn + ":5:", interpreted.StopMessage!);
            Check.Equal(interpreted.StopMessage!.TrimEnd(), compiled.Error.Replace("/private" + kit.Folder, kit.Folder, StringComparison.Ordinal).TrimEnd());
        }

        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "app.agni").ConfigureAwait(false);
        Check.Equal(compiled.ExitCode, run.ExitCode, run.Error);
        Check.Equal(actual, run.Output);
        if (stopIn is null)
        {
            Check.Equal(compiled.Error.ReplaceLineEndings("\n"), run.Error);
        }
        else
        {
            Check.True(run.Error.StartsWith(compiled.Error.ReplaceLineEndings("\n"), StringComparison.Ordinal), run.Error);
            string baseline = Path.Combine(kit.Folder, Path.ChangeExtension(stopIn, ".baseline.json"));
            using var approved = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(baseline, cancellationToken).ConfigureAwait(false));
            Check.Equal("total", approved.RootElement.GetProperty("reReview")[0].GetProperty("function").GetString());
            Check.Contains("price.baseline.json", run.Error);
        }
    }

    private static async Task BuildLibraryAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("module-library");
        await WriteAsync(kit, "use price\npub fn total() -> Int { return price.unit() * 2 }",
            [("price", "pub fn unit() -> Int { return 4 }")], cancellationToken).ConfigureAwait(false);
        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", "app.agni").ConfigureAwait(false);
        Check.Equal(1, build.ExitCode, build.Error);
        Check.Equal("app.agni has no main, so there is no program to build. Use agni check or agni test for a library.\n", build.Error, "a program needs main");
        Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
    }

    private static async Task<string> WriteAsync(CliKit kit, string entry, (string Module, string Source)[] imports,
        CancellationToken cancellationToken)
    {
        foreach ((string module, string source) in imports)
        {
            await kit.WriteAsync(module + ".agni", WithIntents(source), cancellationToken).ConfigureAwait(false);
        }

        return await kit.WriteAsync("app.agni", WithIntents(entry), cancellationToken).ConfigureAwait(false);
    }

    private static string WithIntents(string source)
    {
        string intent = new string('/', 2) + " Provides a value to the importing module.";
        return string.Concat(source.Split('\n').Select(line =>
            (line.StartsWith("pub fn ", StringComparison.Ordinal) ? intent + "\n" : string.Empty) + line + "\n"));
    }

    private static string CheckAssembly(CliKit kit, string assembly, string[] modules, bool hasMain)
    {
        string bin = Path.Combine(kit.Folder, "bin");
        string dll = Path.Combine(bin, assembly + ".dll");
        Check.SameItems(new[] { assembly + ".dll", AgniCompiler.RuntimeLibraryName }.Order(StringComparer.Ordinal),
            Directory.GetFiles(bin, "*.dll").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal));
        using var pe = new PEReader(File.OpenRead(dll));
        MetadataReader metadata = pe.GetMetadataReader();
        Check.Equal(assembly, metadata.GetString(metadata.GetAssemblyDefinition().Name));
        Check.Equal(hasMain, pe.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress != 0);
        using MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(Path.Combine(bin, assembly + ".pdb")));
        MetadataReader pdb = provider.GetMetadataReader();
        Check.Equal(modules.Length, pdb.Documents.Count);
        var classes = new List<string>();
        var itemOwners = new List<string>();
        foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            string name = metadata.GetString(type.Name);
            if (type.IsNested)
            {
                TypeDefinition enclosing = metadata.GetTypeDefinition(type.GetDeclaringType());
                if (name == "Item")
                {
                    itemOwners.Add(metadata.GetString(enclosing.Name));
                }

                continue;
            }

            if (name == "<Module>" || type.Attributes.HasFlag(TypeAttributes.Interface))
            {
                continue;
            }

            classes.Add(name);
            foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
            {
                MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
                string methodName = metadata.GetString(method.Name);
                MethodDebugInformation debug = pdb.GetMethodDebugInformation(methodHandle);
                if (debug.Document.IsNil && method.Attributes.HasFlag(MethodAttributes.Abstract))
                {
                    continue;
                }

                Check.Equal(name + ".agni", Path.GetFileName(pdb.GetString(pdb.GetDocument(debug.Document).Name)));
                if (methodName == "unit" && name == "price" && hasMain)
                {
                    Check.Equal(MethodAttributes.Assembly, method.Attributes & MethodAttributes.MemberAccessMask);
                }

                if (methodName == "total" && name == "price")
                {
                    Check.Equal(MethodAttributes.Public, method.Attributes & MethodAttributes.MemberAccessMask);
                }
            }
        }

        Check.SameItems(modules.Order(StringComparer.Ordinal), classes.Order(StringComparer.Ordinal));
        if (modules.Contains("stock", StringComparer.Ordinal))
        {
            Check.SameItems(["price", "stock"], itemOwners.Order(StringComparer.Ordinal));
        }
        return dll;
    }
}
