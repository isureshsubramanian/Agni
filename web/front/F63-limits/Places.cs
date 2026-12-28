using System.Runtime.InteropServices;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class Places(int copies)
{
    private const int WaitingForEachCopy = 4;

    private readonly Lock gate = new();
    private readonly Dictionary<Visitor, int> taken = [];
    private int all;

    public int Most { get; } = copies * (1 + WaitingForEachCopy);

    public int MostForOne { get; } = Math.Max(1, Math.Min(copies * (1 + WaitingForEachCopy) / 4, copies - 1));

    public int Taken
    {
        get
        {
            lock (gate)
            {
                return all;
            }
        }
    }

    public Refusal? Take(Visitor visitor, out IDisposable? place)
    {
        place = null;
        lock (gate)
        {
            if (taken.GetValueOrDefault(visitor) >= MostForOne)
            {
                return new Refusal(429, "Too many requests at the same time. Please wait a moment.", Events.LimitReached, "places for one visitor", RetryAfterSeconds: 1);
            }

            if (all >= Most)
            {
                return new Refusal(503, "Too many visitors at the moment. Please try again.", Events.LimitReached, "places", RetryAfterSeconds: 1);
            }

            all++;
            CollectionsMarshal.GetValueRefOrAddDefault(taken, visitor, out _)++;
        }

        place = new Place(this, visitor);
        return null;
    }

    private void GiveBack(Visitor visitor)
    {
        lock (gate)
        {
            all--;
            if (--CollectionsMarshal.GetValueRefOrAddDefault(taken, visitor, out _) <= 0)
            {
                taken.Remove(visitor);
            }
        }
    }

    private sealed class Place(Places places, Visitor visitor) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0)
            {
                places.GiveBack(visitor);
            }
        }
    }
}
