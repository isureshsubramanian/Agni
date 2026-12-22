using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ExplainProgram
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<IReadOnlyList<string>> EntriesAsync(string folder, string? reaching, CancellationToken cancellationToken)
    {
        Dictionary<string, (string Path, HashSet<string> Uses)> files;
        try
        {
            files = await ReadUsesAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return [];
        }

        var used = new HashSet<string>(files.SelectMany(static pair => pair.Value.Uses.Where(name => name != pair.Key)), StringComparer.Ordinal);
        string[] roots = [.. files.Keys.Where(name => !used.Contains(name)).Order(StringComparer.Ordinal)];
        if (reaching is null)
        {
            return [.. roots.Select(name => files[name].Path)];
        }

        return [.. roots.Where(root => root != reaching && Reaches(files, root, reaching)).Select(name => files[name].Path)];
    }

    private static bool Reaches(Dictionary<string, (string Path, HashSet<string> Uses)> files, string root, string target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { root };
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            foreach (string next in files[pending.Pop()].Uses)
            {
                if (next == target)
                {
                    return true;
                }

                if (files.ContainsKey(next) && seen.Add(next))
                {
                    pending.Push(next);
                }
            }
        }

        return false;
    }

    private static async Task<Dictionary<string, (string Path, HashSet<string> Uses)>> ReadUsesAsync(string folder, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, (string Path, HashSet<string> Uses)>(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(folder, "*.agni").Where(static p => p.EndsWith(".agni", SingleFileCommands.ExtensionComparison)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            int start = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            string text = Utf8.GetString(bytes, start, bytes.Length - start);
            SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, text)), cancellationToken).ConfigureAwait(false);
            var uses = new HashSet<string>(StringComparer.Ordinal);
            foreach (SyntaxNode line in tree.Root.ChildNodes().Where(static n => n.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine && !n.ChildNodes().Any()))
            {
                if (line.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName) is { IsMissing: false } token)
                {
                    uses.Add(tree.TextOf(token));
                }
            }

            files[Path.GetFileNameWithoutExtension(path)] = (path, uses);
        }

        return files;
    }
}
