using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Emit;

public sealed record TestBuild(
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<string> Problems,
    ProgramFiles? Files,
    IReadOnlyList<string> TestNames,
    bool Refused)
{
    public string? RuntimeAssetProblem { get; init; }

    public IReadOnlyList<string> TestFiles { get; init; } = [];
}

public static class AgniTestCompiler
{
    public static Task<TestBuild> CompileAsync(
        string sourceText, string fileName, string outputFolder, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken) =>
        CompileAsync(sourceText, fileName, outputFolder, profile, dotnetRoot, AgniCompiler.DefaultRuntimeLibraryPath, cancellationToken);

    public static async Task<TestBuild> CompileAsync(
        string sourceText,
        string fileName,
        string outputFolder,
        TargetProfile profile,
        string dotnetRoot,
        string runtimeLibraryPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(dotnetRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeLibraryPath);

        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(fileName, sourceText)), cancellationToken).ConfigureAwait(false);
        CheckedProgram checkedProgram = await AgniCompiler.LoadProgramAsync(tree.File, profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        return await CompileAsync(checkedProgram, fileName, outputFolder, profile, dotnetRoot, runtimeLibraryPath, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<TestBuild> CompileAsync(
        CheckedProgram checkedProgram, string fileName, string outputFolder, TargetProfile profile,
        string dotnetRoot, string runtimeLibraryPath, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkedProgram);
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
        {
            return Refuse(diagnostics);
        }

        CoreProgram lowered = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedProgram), cancellationToken).ConfigureAwait(false);
        CoreProgram program = lowered.Modules is not null
            ? lowered with
            {
                Tests = [.. lowered.Tests.Where(t => lowered.SourceAt(t.Span) == lowered.Source),
                    .. lowered.Tests.Where(t => lowered.SourceAt(t.Span) != lowered.Source && lowered.ModuleAt(t.Span) is { IsPackage: false })],
            }
            : lowered;

        string[] names = [.. program.Tests.Select(t => program.SourceAt(t.Span) == program.Source ? t.Name : program.ShownName(t.Name))];
        string[] files = [.. program.Tests.Select(t => CoreProgram.ShownPath(program.SourceAt(t.Span)))];
        IReadOnlyList<string> programProblems = await DeepWork.RunAsync(() => CodeGenTests.CheckTestProgram(program), cancellationToken).ConfigureAwait(false);
        if (programProblems.Count != 0)
        {
            return Refuse(diagnostics, programProblems);
        }

        if (names.Length == 0)
        {
            return new TestBuild(diagnostics, [], null, names, Refused: false) { TestFiles = files };
        }

        if (!File.Exists(runtimeLibraryPath))
        {
            return Refuse(diagnostics, ["The Agni run-time library '" + runtimeLibraryPath + "' was not found; compiled programs need it next to them."]);
        }

        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(profile, dotnetRoot, PackageLibraries.CatalogLibraries(runtimeLibraryPath), cancellationToken)
            .ConfigureAwait(false);
        if (!catalog.Succeeded)
        {
            return Refuse(diagnostics, catalog.Problems);
        }

        using ReferenceCatalog references = catalog.Value;
        if (CodeGenerator.LibraryNameClash(CodeGenerator.ProgramNameFor(fileName), references) is { } clash)
        {
            return Refuse(diagnostics, [clash]);
        }

        Outcome<ProgramWriter> writer = await DeepWork.RunAsync(() => CodeGenTests.Generate(program, references, profile, CodeGenerator.ProgramNameFor(fileName)), cancellationToken).ConfigureAwait(false);
        if (!writer.Succeeded)
        {
            return Refuse(diagnostics, writer.Problems);
        }

        try
        {
            ProgramFiles written = await OutputFiles.WriteAsync(outputFolder,
                token => writer.Value.SaveAsync(outputFolder, token), cancellationToken).ConfigureAwait(false);
            string runtimeCopy = Path.Combine(outputFolder, AgniCompiler.RuntimeLibraryName);
            await OutputFiles.CopyRuntimeAsync(runtimeLibraryPath, runtimeCopy, cancellationToken).ConfigureAwait(false);
            await PackageLibraries.CopyRuntimeAsync(outputFolder, cancellationToken).ConfigureAwait(false);
            return new TestBuild(diagnostics, [], written, names, Refused: false) { TestFiles = files };
        }
        catch (RuntimeAssetReadException exception)
        {
            return Refuse(diagnostics, [exception.Message]) with { RuntimeAssetProblem = exception.Message };
        }
    }

    private static TestBuild Refuse(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? problems = null) =>
        new(diagnostics, problems ?? [], null, [], Refused: true);

}
