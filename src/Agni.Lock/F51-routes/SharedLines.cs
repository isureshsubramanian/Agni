using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Lock;

public static class SharedLines
{
    public static IReadOnlyList<OpenItem> Of(CheckedFile file, string program)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(program);
        SourceFile source = file.Tree.File;
        return [.. file.TableLines
            .Where(static line => line.Kind == TableLineKind.Shared)
            .OrderBy(static line => line.Span.Start)
            .Select(line => new OpenItem(
                OpenKind.SharedTable,
                program,
                line.Table.ToLowerInvariant(),
                string.Empty,
                source.Text.Substring(line.Span.Start, line.Span.Length),
                new SourceLocation(source, line.Span)))];
    }

    public static bool IsTableName(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length is > 0 and <= 128 && (char.IsAsciiLetterLower(text[0]) || text[0] == '_')
            && text.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
    }
}
