using System.Collections.Concurrent;

namespace Agni.Web;

internal sealed class VisitorHolds
{
    private readonly ConcurrentDictionary<string, int> _holding = new(StringComparer.Ordinal);

    public int Size => _holding.Count;

    public bool Take(string visitor, int most) => _holding.AddOrUpdate(visitor, 1, static (_, count) => count + 1) <= most;

    public void Release(string visitor)
    {
        while (true)
        {
            int left = _holding[visitor];
            bool done = left > 1
                ? _holding.TryUpdate(visitor, left - 1, left)
                : _holding.TryRemove(new KeyValuePair<string, int>(visitor, left));
            if (done)
            {
                return;
            }
        }
    }
}
