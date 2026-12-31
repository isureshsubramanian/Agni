using Agni.Syntax;

namespace Agni.Semantics;

public static class ReachedFiles
{
    public static IReadOnlyList<CheckedFile> From(CheckedProgram program, CheckedFile start)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(start);
        var found = new HashSet<CheckedFile>(ReferenceEqualityComparer.Instance);
        var waiting = new Queue<CheckedFile>([start]);
        while (waiting.TryDequeue(out CheckedFile? file))
        {
            if (!found.Add(file))
            {
                continue;
            }

            foreach (SyntaxNode line in file.Tree.Root.ChildNodes().Where(static node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine))
            {
                if (!line.ChildNodes().Any() && TreeReader.NameToken(line) is { IsMissing: false } name
                    && program.Files.TryGetValue(file.Tree.TextOf(name), out CheckedFile? used))
                {
                    waiting.Enqueue(used);
                }
            }
        }

        return [start, .. found.Where(file => file != start).OrderBy(static file => file.Tree.File.Path, StringComparer.Ordinal)];
    }
}
