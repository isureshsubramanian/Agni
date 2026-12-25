namespace Agni.Web;

internal sealed class MinuteCounter(int most, TimeProvider clock)
{
    public const int SharedBuckets = 4096;

    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private long _minute;

    public int Size
    {
        get
        {
            lock (_gate)
            {
                return _counts.Count;
            }
        }
    }

    public bool IsFull(string who, int limit)
    {
        long minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        lock (_gate)
        {
            return minute == _minute && _counts.GetValueOrDefault(who) >= limit;
        }
    }

    public bool Take(string who, int limit, out int wait)
    {
        long seconds = clock.GetUtcNow().ToUnixTimeSeconds();
        long minute = seconds / 60;
        wait = (int)(60 - (seconds % 60));
        lock (_gate)
        {
            if (minute != _minute)
            {
                _counts.Clear();
                _minute = minute;
            }

            if (!_counts.TryGetValue(who, out int count) && _counts.Count >= most - SharedBuckets)
            {
                who = "rest " + ((uint)StringComparer.Ordinal.GetHashCode(who) % SharedBuckets);
                _counts.TryGetValue(who, out count);
            }

            if (count >= limit)
            {
                return false;
            }

            _counts[who] = count + 1;
            return true;
        }
    }
}
