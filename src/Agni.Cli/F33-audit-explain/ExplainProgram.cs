using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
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

        string[] programs = [.. files.Keys.Where(name => !ProofCode.IsProofFile(files[name].Path))];
        string[] roots = Roots(reaching is null ? files.Keys : programs);
        string[] executableRoots = [.. roots.Where(static path => !ProofCode.IsProofFile(path))];
        return executableRoots.Length > 0 ? executableRoots : roots.Length > 0 ? roots : Roots(files.Keys);

        string[] Roots(IEnumerable<string> candidates)
        {
            string[] names = [.. candidates];
            var used = new HashSet<string>(names.SelectMany(name => files[name].Uses.Where(use => use != name)), StringComparer.Ordinal);
            return [.. names.Where(name => !used.Contains(name) && (reaching is null || Reaches(files, name, reaching)))
                .Order(StringComparer.Ordinal).Select(name => files[name].Path)];
        }
    }

    private static bool Reaches(Dictionary<string, (string Path, HashSet<string> Uses)> files, string root, string target)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { root };
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            foreach (string next in files[pending.Pop()].Uses)
            {
                if (next == target && root != target)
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
