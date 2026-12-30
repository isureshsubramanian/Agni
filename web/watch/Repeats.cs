using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AgniWatch;

internal sealed class Repeats(TimeProvider time, Action<LogLine, long?> append)
{
    private const int Capacity = 10_000;
    private const int First = 5;
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private readonly Dictionary<Key, Seen> entries = new(Capacity);
    private readonly Queue<Seen> oldest = new(Capacity);

    public void Write(string who, string from, string address, string detail, LogLine line, long now)
    {
        Flush(now);
        Key key = new(line.Kind.Number, who, from, address, detail, line.Status);
        if (!entries.TryGetValue(key, out Seen? seen))
        {
            if (entries.Count == Capacity)
            {
                RemoveOldest();
            }

            seen = new(key, now);
            entries.Add(key, seen);
            oldest.Enqueue(seen);
        }

        if (seen.Count++ < First)
        {
            append(line, null);
        }
        else
        {
            seen.Summary ??= line with { Request = "", Milliseconds = 0 };
        }
    }

    public void Flush(long now)
    {
        while (oldest.TryPeek(out Seen? seen) && time.GetElapsedTime(seen.Start, now) >= Window)
        {
            RemoveOldest();
        }
    }

    public void Finish()
    {
        while (oldest.Count > 0)
        {
            RemoveOldest();
        }
    }

    private void RemoveOldest()
    {
        Seen seen = oldest.Dequeue();
        entries.Remove(seen.Key);
        if (seen.Summary is { } summary)
        {
            append(summary, seen.Count - First);
        }
    }

    public static string Match(string? original, string clean) =>
        original is null || original == clean
            ? clean
            : "\0" + Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(original.AsSpan())));

    private readonly record struct Key(int Kind, string Who, string From, string Address, string Detail, int Status);

    private sealed class Seen(Key key, long start)
    {
        public Key Key { get; } = key;
        public long Start { get; } = start;
        public long Count { get; set; }
        public LogLine? Summary { get; set; }
    }
}
