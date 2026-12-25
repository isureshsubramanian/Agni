using Agni.Semantics;

namespace Agni.Lock;

public static class OpenItems
{
    public static IReadOnlyList<OpenItem> Of(CheckedFile file, string program) =>
        [.. PublicRoutes.Of(file, program).Concat(SharedLines.Of(file, program)).OrderBy(static item => item.Location.Span.Start)];
}
