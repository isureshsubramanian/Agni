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
    bool Refused);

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
            ? lowered with { Tests = [.. lowered.Tests.Where(t => lowered.SourceAt(t.Span) == lowered.Source)] }
            : lowered;

        string[] names = [.. program.Tests.Select(static t => t.Name)];
        IReadOnlyList<string> programProblems = await DeepWork.RunAsync(() => CodeGenTests.CheckTestProgram(program), cancellationToken).ConfigureAwait(false);
        if (programProblems.Count != 0)
        {
            return Refuse(diagnostics, programProblems);
        }

        if (names.Length == 0)
        {
            return new TestBuild(diagnostics, [], null, names, Refused: false);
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

        ProgramFiles files = await writer.Value.SaveAsync(outputFolder, cancellationToken).ConfigureAwait(false);
        string runtimeCopy = Path.Combine(outputFolder, AgniCompiler.RuntimeLibraryName);
        if (!string.Equals(Path.GetFullPath(runtimeCopy), Path.GetFullPath(runtimeLibraryPath), StringComparison.Ordinal))
        {
            await CopyAsync(runtimeLibraryPath, runtimeCopy, cancellationToken).ConfigureAwait(false);
        }

        await PackageLibraries.CopyRuntimeAsync(outputFolder, cancellationToken).ConfigureAwait(false);
        return new TestBuild(diagnostics, [], files, names, Refused: false);
    }

    private static TestBuild Refuse(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? problems = null) =>
        new(diagnostics, problems ?? [], null, [], Refused: true);

    private static async Task CopyAsync(string from, string to, CancellationToken cancellationToken)
    {
        var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using (source.ConfigureAwait(false))
        {
            var target = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (target.ConfigureAwait(false))
            {
                await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
