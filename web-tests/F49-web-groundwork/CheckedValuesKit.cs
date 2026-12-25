using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class CheckedValuesKit
{
    public static string Sample(string name)
    {
        using Stream stream = typeof(CheckedValuesKit).Assembly.GetManifestResourceStream("F49/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    public static async Task<string> ErrorCodes(string source, CancellationToken cancellationToken)
    {
        CheckedFile file = await ForeignCheck
            .CheckAsync(Parser.Parse(new SourceFile("values.agni", source)), TargetProfiles.Default, DotnetRoot(), cancellationToken).ConfigureAwait(false);
        return string.Join(" ", file.AllDiagnostics.Where(static d => d.Severity == Severity.Error).Select(static d => d.Code).Distinct());
    }

    public static async Task<string> Messages(string source, CancellationToken cancellationToken)
    {
        CheckedFile file = await ForeignCheck
            .CheckAsync(Parser.Parse(new SourceFile("values.agni", source)), TargetProfiles.Default, DotnetRoot(), cancellationToken).ConfigureAwait(false);
        return DiagnosticText.Format(file.AllDiagnostics);
    }

    public static async Task<string> CompileLibrary(string name, string source, DatabaseSettings? database, CancellationToken cancellationToken)
    {
        CheckedFile file = Checker.Check(Parser.Parse(new SourceFile(name + ".agni", source)), null, database);
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(file);
        program = program with { ProvedSafe = Verifier.VerifyForBuild(program, null, cancellationToken).ProvedSafe };
        string folder = Directory.CreateTempSubdirectory("agni-values-").FullName;
        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(TargetProfiles.Default, DotnetRoot(), [typeof(CheckedInt).Assembly.Location], cancellationToken).ConfigureAwait(false);
        using ReferenceCatalog references = catalog.Value;
        Outcome<ProgramWriter> writer = CodeGenerator.Generate(program, references, TargetProfiles.Default, name, allowLibrary: true);
        Check.True(writer.Succeeded, string.Join("\n", writer.Problems));
        ProgramFiles files = await writer.Value.SaveAsync(folder, cancellationToken).ConfigureAwait(false);
        return files.ProgramPath;
    }

    private static string DotnetRoot() => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");
}
