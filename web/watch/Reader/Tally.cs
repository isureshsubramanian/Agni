namespace AgniWatch.Reader;

internal sealed class Tally<T> where T : notnull
{
    private const int Most = 10_000;
    private readonly Dictionary<T, long> counts = [];

    public long Others { get; private set; }

    public long Total { get; private set; }

    public int Different => counts.Count;

    public long this[T key] => counts.GetValueOrDefault(key);

    public void Add(T key, long times)
    {
        Total += times;
        if (counts.Count >= Most && !counts.ContainsKey(key))
        {
            Others += times;
            return;
        }

        counts[key] = counts.GetValueOrDefault(key) + times;
    }

    public IEnumerable<KeyValuePair<T, long>> Largest() => counts.OrderByDescending(static one => one.Value);
}
