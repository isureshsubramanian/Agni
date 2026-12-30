namespace AgniWatch.Reader;

internal sealed class Tally<T> where T : notnull
{
    private const int Kept = 10_000;
    private Dictionary<T, long> counts = [];

    public long Total { get; private set; }

    public long TooLowBy { get; private set; }

    public int Different => counts.Count;

    public long this[T key] => counts.GetValueOrDefault(key);

    public void Add(T key, long times)
    {
        Total += times;
        counts[key] = counts.GetValueOrDefault(key) + times;
        if (counts.Count > 2 * Kept)
        {
            KeyValuePair<T, long>[] all = [.. Largest()];
            TooLowBy += all[Kept].Value;
            counts = all.Take(Kept).ToDictionary();
        }
    }

    public IEnumerable<KeyValuePair<T, long>> Largest() => counts.OrderByDescending(static one => one.Value);

    public string Heading(string heading, int shown) =>
        TooLowBy > 0 ? $"{heading} (the {shown} most frequent of more than {Kept}; each number may be up to {TooLowBy} too low)"
        : Different > shown ? $"{heading} (the {shown} most frequent of {Different})"
        : heading;
}
