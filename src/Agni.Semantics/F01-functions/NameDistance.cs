namespace Agni.Semantics;

internal static class NameDistance
{
    public static int Between(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (int j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                int best = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    best = Math.Min(best, d[i - 2, j - 2] + 1);
                }

                d[i, j] = best;
            }
        }

        int distance = d[a.Length, b.Length];
        return distance == 0 && !string.Equals(a, b, StringComparison.Ordinal) ? 1 : distance;
    }

    public static int Allowed(string name) => name.Length <= 5 ? 1 : 2;

    public static IReadOnlyList<string> Closest(string name, IEnumerable<string> candidates)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(candidates);
        int limit = Allowed(name);
        int best = int.MaxValue;
        var closest = new List<string>();
        foreach (string candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                continue;
            }

            int distance = Between(name, candidate);
            if (name.Length <= 2 && !string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (distance > limit || distance > best)
            {
                continue;
            }

            if (distance < best)
            {
                best = distance;
                closest.Clear();
            }

            closest.Add(candidate);
        }

        closest.Sort(StringComparer.Ordinal);
        return closest;
    }
}
