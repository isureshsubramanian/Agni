namespace Agni.Tooling;

internal static class NameRanking
{
    internal const int MaxQuery = 64;
    internal const int MaxCandidates = 1024;
    internal const int MaxResults = 32;
    private const int MaxName = 256;

    internal static IEnumerable<T> Matches<T>(string query, IEnumerable<T> visible, Func<T, string> name)
    {
        if (query.Length is 0 or > MaxQuery)
        {
            return [];
        }

        return visible.Take(MaxCandidates)
            .Select(item => (Item: item, Score: Score(query, name(item))))
            .Where(static row => row.Score > 0)
            .OrderByDescending(static row => row.Score)
            .Take(MaxResults)
            .Select(static row => row.Item);
    }

    private static int Score(string query, string name)
    {
        if (name.Length > MaxName || name.Length < query.Length)
        {
            return 0;
        }

        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return name.Length == query.Length
                ? (name == query ? 4096 : 4095)
                : 2048 - name.Length;
        }

        int next = 0, previous = -2, score = MaxName + 1 - name.Length;
        for (int i = 0; i < name.Length; i++)
        {
            if (char.ToUpperInvariant(name[i]) != char.ToUpperInvariant(query[next]))
            {
                continue;
            }

            if (i == 0 || name[i - 1] == '_' || char.IsAsciiLetterUpper(name[i]) && char.IsAsciiLetterLower(name[i - 1]))
            {
                score += 8;
            }

            if (i == previous + 1)
            {
                score += 4;
            }

            if (++next == query.Length)
            {
                return score;
            }

            previous = i;
        }

        return 0;
    }
}
