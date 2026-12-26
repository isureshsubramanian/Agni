using Agni.Diagnostics;

namespace Agni.Semantics;

internal sealed record AccessLine(CheckedFile File, TextSpan Span, IReadOnlyList<RouteAccessTerm> Access)
{
    public static IEnumerable<AccessLine> OfFiles(CheckedFile file) =>
        ProofCode.IsProofFile(file.Tree.File.Path) ? [] : file.WebCalls.Files.StaticLines.Select(line => new AccessLine(file, line.Span, line.Access));
}
