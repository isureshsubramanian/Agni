using System.Collections.Immutable;

namespace AgniWeb.Front;

internal static class ReviewedDestinations
{
    internal static IReadOnlyList<string>? Select(
        IEnumerable<string> requested,
        IReadOnlySet<string> verified,
        int maximum,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(verified);
        if (maximum < 0)
        {
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();

        var reviewed = new HashSet<string>(StringComparer.Ordinal);
        var reviewedCount = 0;
        foreach (var name in verified)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reviewedCount == maximum)
            {
                return null;
            }

            reviewedCount++;
            if (!string.IsNullOrWhiteSpace(name))
            {
                reviewed.Add(name);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var selected = ImmutableArray.CreateBuilder<string>();
        foreach (var entry in requested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (selected.Count == maximum
                || string.IsNullOrWhiteSpace(entry)
                || !seen.Add(entry)
                || !reviewed.Contains(entry))
            {
                return null;
            }

            selected.Add(entry);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return selected.ToImmutable();
    }
}
