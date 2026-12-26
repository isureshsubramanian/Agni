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

        Outcome<IReadOnlyList<string>> web = await WebLibraries.ReferencesAsync(profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        if (!web.Succeeded)
        {
            return Refuse([], web.Problems);
        }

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

        bool usesTestServer = WebTestCode.IsUsed(program);
        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(profile, dotnetRoot, [.. PackageLibraries.CatalogLibraries(runtimeLibraryPath), .. WebLibraries.TestLibraries(usesTestServer)], cancellationToken)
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

        PackageLibrarySet libraries = PackageLibraries.Current;
        writer.Value.OldestVersion = JsonCode.OldestVersion(program);
        writer.Value.InvariantGlobalization = !PackageRuntime.NeedsCultures(libraries.PortableRuntime);
        string publicationFolder = OutputLock.ResolveOutputFolder(outputFolder);
        string lockPath = Path.Combine(publicationFolder, ".agni", "test.lock");
        using IDisposable exclusive = await OutputLock.TakeAsync(lockPath, null, cancellationToken).ConfigureAwait(false);
        string staging = OutputFiles.Stage(publicationFolder);
        try
        {
            ProgramFiles written = await OutputFiles.WriteAsync(outputFolder,
                token => writer.Value.SaveAsync(staging, token), cancellationToken).ConfigureAwait(false);
            string runtimeCopy = Path.Combine(staging, AgniCompiler.RuntimeLibraryName);
            await OutputFiles.CopyRuntimeAsync(runtimeLibraryPath, runtimeCopy, cancellationToken).ConfigureAwait(false);
            await WebLibraries.CopyAsync(profile, staging, cancellationToken).ConfigureAwait(false);
            if (usesTestServer)
            {
                await WebLibraries.CopyTestLibraryAsync(staging, cancellationToken).ConfigureAwait(false);
            }

            if (usesTestServer && await StaticFileCopies.WriteAsync(program, staging, written.ProgramPath, cancellationToken).ConfigureAwait(false) is { } changed)
            {
                return Refuse(diagnostics, [changed]);
            }

            await PackageLibraries.CopyRuntimeAsync(publicationFolder, staging, written.ProgramPath, profile, libraries, cancellationToken).ConfigureAwait(false);
            OutputFiles.Commit(staging, publicationFolder, libraries.PortableRuntime.Count == 0 ? PackageRuntime.ManifestName(written.ProgramPath) : null);
            written = new ProgramFiles(
                Path.Combine(outputFolder, Path.GetFileName(written.ProgramPath)),
                Path.Combine(outputFolder, Path.GetFileName(written.PdbPath)),
                Path.Combine(outputFolder, Path.GetFileName(written.RuntimeConfigPath)));
            return new TestBuild(diagnostics, [], written, names, Refused: false) { TestFiles = files };
        }
        catch (PackageRuntimeConflictException exception)
        {
            return Refuse(diagnostics, [exception.Message]);
        }
        catch (RuntimeAssetReadException exception)
        {
            return Refuse(diagnostics, [exception.Message]) with { RuntimeAssetProblem = exception.Message };
        }
        finally
        {
            OutputFiles.Remove(staging);
        }
    }

    private static TestBuild Refuse(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? problems = null) =>
        new(diagnostics, problems ?? [], null, [], Refused: true);

}
