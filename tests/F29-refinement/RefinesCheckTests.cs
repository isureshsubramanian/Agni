using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;

namespace Agni.Tests.Refinement;

internal static class RefinesCheckTests
{
    private const string Simple = """
        pub fn sum_to(n: Int) -> Int
            requires n >= 0
            ensures result >= old(n)
        {
            return n * (n + 1) / 2
        }
        """;

    private const string Fast = """
        pub fn sum_to(n: Int) -> Int
            ensures result >= 0 and old(n + 1) > 0
        {
            return n * (n + 1) / 2
        }
        """;

    [Test]
    private static Task Refinement_checks(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("inherits promises and imports public types", token => AcceptAsync(explicitUse: false, token)),
                ("explicit use shares the implicit import", token => AcceptAsync(explicitUse: true, token)),
                ("R5 weakened promise", token => RejectFixtureAsync(5, DiagnosticCodes.RefiningFunctionRequires, token)),
                ("R6 missing public function", token => RejectFixtureAsync(6, DiagnosticCodes.RefiningFunctionMissing, token)),
                ("R7 missing module", token => RejectFixtureAsync(7, DiagnosticCodes.ModuleFileMissing, token)),
                ("missing function", token => RejectAsync("", Simple, DiagnosticCodes.RefiningFunctionMissing, "simple_sum", token)),
                ("private counterpart", token => RejectAsync(Fast.Replace("pub ", ""), Simple, DiagnosticCodes.RefiningFunctionMissing, "sum_to", token)),
                ("different parameter name", token => RejectAsync(Fast.Replace("n:", "x:").Replace(" n ", " x ").Replace("(n ", "(x "), Simple, DiagnosticCodes.RefiningSignatureMismatch, "sum_to", token)),
                ("different parameter type", token => RejectAsync("pub fn sum_to(n: Byte) -> Int { return 0 }", Simple, DiagnosticCodes.RefiningSignatureMismatch, "sum_to", token)),
                ("written requirement", token => RejectAsync(Fast.Replace("    ensures", "    requires n < 100\n    ensures"), Simple,
                    DiagnosticCodes.RefiningFunctionRequires, "requires", token, machineSafe: true)),
                ("extra public function", token => RejectAsync(Fast + "\npub fn another() {}", Simple, DiagnosticCodes.RefiningFunctionExtra, "another", token)),
                ("missing module", token => RejectAsync(Fast, null, DiagnosticCodes.ModuleFileMissing, "simple_sum", token)),
                ("self refinement", token => RejectAsync(Fast, null, DiagnosticCodes.InvalidRefinementTarget, "fast", token, target: "fast")),
                ("proof target", token => RejectAsync(Fast, Simple, DiagnosticCodes.InvalidRefinementTarget, "simple_sum", token, simpleFile: "simple_sum.proof.agni")),
                ("refinement chain", token => RejectAsync(Fast, "refines base_sum\n" + Fast, DiagnosticCodes.InvalidRefinementTarget, "simple_sum", token, baseSource: Simple)),
                ("excess header text", token => RejectAsync(Fast, Simple, DiagnosticCodes.UnexpectedToken, "extra", token, target: "simple_sum extra")),
                ("duplicate header", token => RejectAsync("refines simple_sum\n" + Fast, Simple, DiagnosticCodes.InvalidRefinesLine, "refines", token)),
            ],
            cancellationToken);

    [Test]
    private static Task Refinement_runs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("refining function prints its result", token => RunAsync("3", Fast, "6\n", 0, null, token)),
                ("inherited requires stops the call", token => RunAsync("-1", Fast, "", 70, "requires n >= 0 (from simple_sum)", token)),
                ("inherited ensures checks the old value", token => RunAsync("3", Fast.Replace("n * (n + 1) / 2", "0"), "", 70,
                    "ensures result >= old(n) (from simple_sum)", token)),
            ],
            cancellationToken);

    private static async Task RejectFixtureAsync(int sample, DiagnosticCodeInfo expected, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("refines-sample");
        string path = Path.Combine(kit.Folder, "fast.agni");
        await File.WriteAllTextAsync(path, TwinTests.Fixture(sample, "fast.agni"), cancellationToken).ConfigureAwait(false);
        if (sample != 7)
        {
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, "simple_sum.agni"), TwinTests.Fixture(sample, "simple_sum.agni"), cancellationToken).ConfigureAwait(false);
        }

        CheckedProgram checkedProgram = await ProgramLoader.LoadAsync(path, cancellationToken).ConfigureAwait(false);
        Diagnostic error = checkedProgram.AllDiagnostics.Single(diagnostic => diagnostic.Severity == Severity.Error);
        Check.Equal(expected.Code, error.Code, error.Message);
        Check.Equal(path, error.Location.File.Path);
    }

    private static async Task AcceptAsync(bool explicitUse, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("refines-check");
        const string simple = "pub record Item {\n    n: Int\n}\npub fn item(n: Int) -> Item { return Item(n: n) }\n";
        const string fast = "pub fn item(n: Int) -> simple_sum.Item { return simple_sum.Item(n: n) }\nfn extra() {}\n";
        string importing = explicitUse ? "use simple_sum\n" + fast : fast;
        CheckedProgram program = await LoadAsync(kit.Folder, importing + Fast, simple + Simple, cancellationToken).ConfigureAwait(false);
        Check.True(!program.HasErrors, DiagnosticText.Format(program.AllDiagnostics));
        FunctionSymbol function = program.EntryFile.Functions.Single(function => function.Name == "sum_to");
        Check.Equal(2, function.InheritedPromises.Count);
        Check.True(ReferenceEquals(program.Files["simple_sum"], function.InheritedPromises[0].SimpleModule), "the promises retain their source module");
    }

    private static async Task RejectAsync(string fast, string? simple, DiagnosticCodeInfo expected, string span,
        CancellationToken cancellationToken, bool machineSafe = false, string target = "simple_sum",
        string simpleFile = "simple_sum.agni", string? baseSource = null)
    {
        using CodeGenKit kit = CodeGenKit.Open("refines-reject");
        if (baseSource is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, "base_sum.agni"), WithIntents(baseSource), cancellationToken).ConfigureAwait(false);
        }

        CheckedProgram program = await LoadAsync(kit.Folder, fast, simple, cancellationToken, target, simpleFile).ConfigureAwait(false);
        Diagnostic[] errors = [.. program.AllDiagnostics.Where(diagnostic => diagnostic.Severity == Severity.Error)];
        Check.Equal(1, errors.Length, DiagnosticText.Format(errors));
        Diagnostic error = errors[0];
        Check.Equal(expected.Code, error.Code, error.Message);
        Check.Equal("fast.agni", Path.GetFileName(error.Location.File.Path));
        Check.Equal(span, error.Location.File.Text.Substring(error.Location.Span.Start, error.Location.Span.Length));
        Check.Equal(machineSafe, error.Fixes.Single().IsMachineSafe);
        if (machineSafe)
        {
            FixResult repair = FixApplier.Apply(error.Location.File, [error]);
            Check.True(repair.Succeeded, "the requires line can be removed by the fix");
            Check.Equal(1, repair.AppliedFixes);
            await File.WriteAllTextAsync(error.Location.File.Path, repair.Text, cancellationToken).ConfigureAwait(false);
            CheckedProgram repaired = await ProgramLoader.LoadAsync(error.Location.File.Path, cancellationToken).ConfigureAwait(false);
            Check.True(!repaired.HasErrors, DiagnosticText.Format(repaired.AllDiagnostics));
        }
    }

    private static async Task RunAsync(string argument, string fast, string output, int exitCode, string? promise, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("refines-run");
        CheckedProgram checkedProgram = await LoadAsync(kit.Folder,
            fast + "\nfn main() { print(\"{sum_to(" + argument + ")}\") }\n", Simple, cancellationToken).ConfigureAwait(false);
        Check.True(!checkedProgram.HasErrors, DiagnosticText.Format(checkedProgram.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(checkedProgram.EntryFile);
        using var printed = new StringWriter { NewLine = "\n" };
        CoreRunResult interpreted = await CoreInterpreter.RunMainAsync(program, printed, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(output, printed.ToString());
        Check.Equal(exitCode, interpreted.ExitCode ?? -1, interpreted.StopMessage ?? string.Empty);
        if (promise is not null)
        {
            Check.True(interpreted.StopMessage?.Contains(promise, StringComparison.Ordinal) == true, interpreted.StopMessage ?? string.Empty);
        }

        string dotnetRoot = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder was not found.");
        var catalog = await ReferenceCatalog.OpenAsync(TargetProfiles.Default, dotnetRoot, [WriterKit.RuntimeLibraryPath], cancellationToken).ConfigureAwait(false);
        Check.True(catalog.Succeeded, string.Join("\n", catalog.Problems));
        using ReferenceCatalog references = catalog.Value;
        var writer = CodeGenerator.Generate(program, references, TargetProfiles.Default, "fast");
        Check.True(writer.Succeeded, string.Join("\n", writer.Problems));
        ProgramFiles files = await writer.Value.SaveAsync(kit.OutputFolder, cancellationToken).ConfigureAwait(false);
        File.Copy(WriterKit.RuntimeLibraryPath, Path.Combine(kit.OutputFolder, Path.GetFileName(WriterKit.RuntimeLibraryPath)));
        ProcessResult compiled = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(output, compiled.Output);
        Check.Equal(exitCode, compiled.ExitCode, compiled.Error);
        Check.Equal(interpreted.StopMessage ?? string.Empty, compiled.Error);
    }

    private static string WithIntents(string source) =>
        source.Replace("pub fn ", new string('/', 2) + " Provides a public operation of the module.\npub fn ", StringComparison.Ordinal);

    private static async Task<CheckedProgram> LoadAsync(string folder, string fast, string? simple, CancellationToken cancellationToken,
        string target = "simple_sum", string simpleFile = "simple_sum.agni")
    {
        string path = Path.Combine(folder, "fast.agni");
        await File.WriteAllTextAsync(path, $"refines {target}\n{WithIntents(fast)}\n", cancellationToken).ConfigureAwait(false);
        if (simple is not null)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, simpleFile), WithIntents(simple), cancellationToken).ConfigureAwait(false);
        }

        return await ProgramLoader.LoadAsync(path, cancellationToken).ConfigureAwait(false);
    }
}
