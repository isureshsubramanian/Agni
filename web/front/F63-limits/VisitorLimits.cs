using System.Collections.Concurrent;
using System.Net;
using AgniWatch;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgniWeb.Front;

internal sealed class VisitorLimits(Settings settings, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, (long Minute, int Count)> counts = new(StringComparer.Ordinal);
    private int places;

    public void SetUp(KestrelServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Limits.MaxRequestBodySize = settings.BodyBytes;
    }

    public Refusal? Enter(IPAddress? from, string person)
    {
        long minute = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        int most = person.Length > 0 ? settings.RequestsPerMinutePerson : settings.RequestsPerMinuteNetwork;
        (_, int count) = counts.AddOrUpdate(person.Length > 0 ? "person " + person : "network " + from, (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
        return count <= most ? null : new Refusal(429, "Too many requests. Please wait a moment.", Events.LimitReached, "requests a minute", RetryAfterSeconds: 60);
    }

    public Refusal? TakePlace(IPAddress? from, string person, out IDisposable? place)
    {
        Interlocked.Increment(ref places);
        place = new Place(this);
        return null;
    }

    private sealed class Place(VisitorLimits limits) : IDisposable
    {
        private int given;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref given, 1) == 0)
            {
                Interlocked.Decrement(ref limits.places);
            }
        }
    }
}
