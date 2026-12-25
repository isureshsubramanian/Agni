using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Lock;

internal static class PublicStaticLines
{
    public static IEnumerable<OpenItem> Of(CheckedFile file, string program, string module)
    {
        SourceFile source = file.Tree.File;
        return file.WebCalls.Files.StaticLines
            .Where(static line => line.IsPublic)
            .OrderBy(static line => line.Span.Start)
            .Select(line => new OpenItem(
                OpenKind.PublicFiles,
                program,
                line.Address,
                module + "." + line.Folder,
                source.Text.Substring(line.Span.Start, line.Span.Length),
                new SourceLocation(source, line.Span)));
    }
}
