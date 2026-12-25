using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    internal static IReadOnlyList<CoreStaticLine> StaticLinesOf(CheckedFile file, CoreNames names)
    {
        FileRouteParts parts = file.WebCalls.Files;
        return [.. parts.StaticLines.Select(line => new CoreStaticLine(
            new WebStaticLine(
                line.Address,
                line.Folder,
                [.. line.Access.Select(term => new WebAccess(term.Kind, term.Case is { } made ? names.TypeOf(made.Owner.Type).Name : string.Empty, term.Case?.Name ?? string.Empty))],
                [.. parts.FilesOf(line).Select(static entry => new WebStaticFile(entry.Address, entry.RelativePath, entry.Length, entry.ContentType, entry.Hash, entry.Parts))],
                default),
            line.Span,
            parts.FolderOf(line) ?? string.Empty))];
    }
}
