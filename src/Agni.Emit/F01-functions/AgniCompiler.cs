using Agni.Core;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Emit;

public sealed class CompileResult
{
    internal CompileResult(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> problems, ProgramFiles? files, string? runtimeLibraryPath)
    {
        Diagnostics = diagnostics;
        Problems = problems;
        Files = files;
        RuntimeLibraryPath = runtimeLibraryPath;
    }

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public IReadOnlyList<string> Problems { get; }

    public ProgramFiles? Files { get; }

    public string? RuntimeLibraryPath { get; }

    public bool Succeeded => Files is not null;
}

public static class AgniCompiler
{
    public const string RuntimeLibraryName = "Agni.Runtime.dll";

    public static string DefaultRuntimeLibraryPath => Path.Combine(AppContext.BaseDirectory, RuntimeLibraryName);

    public static Task<CompileResult> CompileAsync(
        string sourceText, string fileName, string outputFolder, TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken) =>
        CompileAsync(sourceText, fileName, outputFolder, profile, dotnetRoot, DefaultRuntimeLibraryPath, cancellationToken);

    public static async Task<CompileResult> CompileAsync(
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
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, profile, dotnetRoot, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (checkedFile.HasErrors)
        {
            return Refused(diagnostics);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> programProblems = await DeepWork.RunAsync(() => CodeGenerator.CheckProgram(program), cancellationToken).ConfigureAwait(false);
        if (programProblems.Count != 0)
        {
            return Refused(diagnostics, programProblems);
        }

        CoreProgram lowered = program;
        program = await DeepWork.RunAsync(
            () =>
            {
                VerificationReport built = Verifier.VerifyForBuild(lowered, cancellationToken);
                return KeeperVerdicts.MarkProved(lowered, built) with { ProvedSafe = built.ProvedSafe };
            },
            cancellationToken).ConfigureAwait(false);

        if (!File.Exists(runtimeLibraryPath))
        {
            return Refused(diagnostics, ["The Agni run-time library '" + runtimeLibraryPath + "' was not found; compiled programs need it next to them."]);
        }

        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(profile, dotnetRoot, [runtimeLibraryPath], cancellationToken)
            .ConfigureAwait(false);
        if (!catalog.Succeeded)
        {
            return Refused(diagnostics, catalog.Problems);
        }

        using ReferenceCatalog references = catalog.Value;
        string programName = CodeGenerator.ProgramNameFor(fileName);
        if (CodeGenerator.LibraryNameClash(programName, references) is { } clash)
        {
            return Refused(diagnostics, [clash]);
        }

        Outcome<ProgramWriter> writer = await DeepWork.RunAsync(() => CodeGenerator.Generate(program, references, profile, programName), cancellationToken).ConfigureAwait(false);
        if (!writer.Succeeded)
        {
            return Refused(diagnostics, writer.Problems);
        }

        ProgramFiles files = await writer.Value.SaveAsync(outputFolder, cancellationToken).ConfigureAwait(false);
        string runtimeCopy = Path.Combine(outputFolder, RuntimeLibraryName);
        if (!string.Equals(Path.GetFullPath(runtimeCopy), Path.GetFullPath(runtimeLibraryPath), StringComparison.Ordinal))
        {
            await CopyAsync(runtimeLibraryPath, runtimeCopy, cancellationToken).ConfigureAwait(false);
        }

        return new CompileResult(diagnostics, [], files, runtimeCopy);
    }

    private static CompileResult Refused(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? problems = null) =>
        new(diagnostics, problems ?? [], files: null, runtimeLibraryPath: null);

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
