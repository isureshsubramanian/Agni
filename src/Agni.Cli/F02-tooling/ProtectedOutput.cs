using Agni.Diagnostics;
using Agni.Lock;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ProtectedOutput
{
    public static async Task<string?> ProblemAsync(string entry, string output, CancellationToken cancellationToken)
    {
        string fullOutput;
        FileIdentity? identity;
        try
        {
            fullOutput = FilePaths.Resolve(output);
            if (IsReserved(Path.GetFileName(output)) || IsReserved(Path.GetFileName(fullOutput)))
            {
                return Message(output, fullOutput);
            }

            identity = FileIdentity.Read(output);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw FileWriteException.From(output, exception);
        }

        bool Matches(string path) => string.Equals(Path.GetFullPath(path), fullOutput, StringComparison.Ordinal)
            || (identity is { } file && FileIdentity.Read(path) == file);

        string entryPath = ShownPaths.ExistingPath(entry);
        string folder = Path.GetDirectoryName(entryPath)!;
        string? project = ProjectFileReader.Find(entryPath);
        if (project is not null && Matches(project))
        {
            return Message(output, project);
        }

        string packageLock = Path.Combine(project is null ? folder : Path.GetDirectoryName(project)!, PackageLock.FileName);
        if (Matches(packageLock))
        {
            return Message(output, packageLock);
        }

        var pending = new Stack<string>();
        pending.Push(entryPath);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryPop(out string? path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!visited.Add(path))
            {
                continue;
            }

            if (Matches(path))
            {
                return Message(output, path);
            }

            string baseline = Baseline.PathFor(path);
            if (Matches(baseline))
            {
                return Message(output, baseline);
            }

            if (identity is null)
            {
                continue;
            }

            string text;
            try
            {
                text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            SyntaxTree tree = await DeepWork.RunAsync(
                () => Parser.ParseSource(new SourceFile(path, text), cancellationToken), cancellationToken).ConfigureAwait(false);
            foreach (SyntaxNode line in tree.Root.ChildNodes())
            {
                if (line.Kind is not (SyntaxKind.UseLine or SyntaxKind.RefinesLine) || line.ChildNodes().Any()
                    || line.ChildToken(TokenKind.Name) is not { IsMissing: false } name)
                {
                    continue;
                }

                string dependency = Path.Combine(folder, tree.TextOf(name) + ".agni");
                if (File.Exists(dependency))
                {
                    pending.Push(dependency);
                }
            }
        }

        return null;
    }

    private static bool IsReserved(string name) =>
        string.Equals(name, ShownPaths.ProjectFileName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, PackageLock.FileName, StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(Baseline.Extension, StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".agni", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".agniproj", StringComparison.OrdinalIgnoreCase);

    private static string Message(string output, string input) =>
        $"Writing to '{ShownPaths.Slashes(output)}' would overwrite the program input '{FileProblem.Shown(input)}'. Choose a different output file.";
}
