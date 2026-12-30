using System.Security.Cryptography;
using System.Text;
using AgniWatch;
using AgniWatch.Live;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class Vitals(LiveMeter meter, MemoryWatch memory, IEventLog log, TimeSpan longestWork, TimeProvider time)
{
    public const string HealthPath = "/health";
    public const string OwnHeader = "X-Agni-Own-Visit";
    public const int MostFailures = 3;
    private readonly byte[] word = RandomNumberGenerator.GetBytes(32);
    private int failures;
    private int sick;
    private long lastProgress = time.GetTimestamp();

    public static SiteAddress Health { get; } = new("GET", HealthPath, SiteAddress.Everybody, [], [new Field("healthy", Field.YesNoKind, 0, 0, false)], 0);

    public static Question OwnQuestion { get; } = new("", "", "");

    public LiveMeter Meter => meter;

    public MemoryWatch Memory => memory;

    public string OwnWord => Convert.ToHexString(word);

    public bool Healthy => Volatile.Read(ref sick) == 0;

    public bool IsOwnVisit(HttpRequest request) =>
        request.Path == HealthPath && request.Headers[OwnHeader] is [{ } said]
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(said), Encoding.ASCII.GetBytes(OwnWord));

    public void Visited(bool answered, bool maybeBusy, string problem, bool otherProgress = false)
    {
        if (answered || otherProgress)
        {
            failures = 0;
            lastProgress = time.GetTimestamp();
            if (answered && Interlocked.Exchange(ref sick, 0) == 1)
            {
                log.Write(new Happening(Events.HealthyAgain) { Detail = Events.ConfirmedOwnVisit });
            }
        }
        else if (++failures >= MostFailures && (!maybeBusy || time.GetElapsedTime(lastProgress) > longestWork) && Interlocked.Exchange(ref sick, 1) == 0)
        {
            log.Write(new Happening(Events.NotHealthy) { Detail = $"{failures} times in a row: {problem}" });
        }
    }
}
