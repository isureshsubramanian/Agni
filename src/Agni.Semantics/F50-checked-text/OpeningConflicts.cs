using Agni.Diagnostics;

namespace Agni.Semantics;

internal static class OpeningConflicts
{
    private const string OtherOpening = "the other provider opens here";

    public static void Check(IReadOnlyCollection<CheckedFile> files)
    {
        if (files.Count == 1 && files.First().Diagnostics.Any(static d => d.Related.Any(static related => related.Label == OtherOpening)))
        {
            return;
        }

        var first = new Dictionary<(string Handle, string Setting), (HandleCall Call, SourceLocation Location)>();
        foreach (CheckedFile file in files)
        {
            foreach (var (node, call) in file.HandleCalls.OrderBy(static pair => pair.Key.Span.Start))
            {
                if (call.OpeningSetting is not { } setting)
                {
                    continue;
                }

                var location = new SourceLocation(file.Tree.File, node.Span);
                var key = (call.Library.Package, setting.Name);
                if (first.TryAdd(key, (call, location)))
                {
                    continue;
                }

                var earlier = first[key];
                string earlierValue = earlier.Call.OpeningSetting!.Value;
                if (earlierValue != setting.Value)
                {
                    var diagnostic = new Diagnostic(DiagnosticCodes.ProjectDatabaseKindInvalid.Code, Severity.Error,
                        $"This program opens both \"{earlierValue}\" and \"{setting.Value}\" for '{call.Library.Package}'. Use one provider throughout the program.",
                        location, [new RelatedLocation(earlier.Location, OtherOpening)], null);
                    file.Diagnostics = [.. file.Diagnostics, diagnostic];
                    return;
                }
            }
        }
    }
}
