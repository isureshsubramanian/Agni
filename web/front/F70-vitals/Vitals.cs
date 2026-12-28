using System.Security.Cryptography;
using System.Text;
using AgniWatch;
using AgniWatch.Live;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class Vitals(LiveMeter meter, MemoryWatch memory, IEventLog log)
{
    public const string HealthPath = "/health";
    public const string OwnHeader = "X-Agni-Own-Visit";
    public const int MostFailures = 3;
    private readonly byte[] word = RandomNumberGenerator.GetBytes(32);
    private int failures;

    public static SiteAddress Health { get; } = new("GET", HealthPath, SiteAddress.Everybody, [], [new Field("healthy", Field.YesNoKind, 0, 0, false)], 0);

    public static Question OwnQuestion { get; } = new("", "", "");

    public LiveMeter Meter => meter;

    public MemoryWatch Memory => memory;

    public string OwnWord => Convert.ToHexString(word);

    public bool Healthy => Volatile.Read(ref failures) < MostFailures;

    public bool IsOwnVisit(HttpRequest request) =>
        request.Path == HealthPath && request.Headers[OwnHeader] is [{ } said]
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(said), Encoding.ASCII.GetBytes(OwnWord));

    public void Visited(bool answered, string problem)
    {
        if (answered)
        {
            if (Interlocked.Exchange(ref failures, 0) >= MostFailures)
            {
                log.Write(new Happening(Events.HealthyAgain));
            }
        }
        else if (Interlocked.Increment(ref failures) == MostFailures)
        {
            log.Write(new Happening(Events.NotHealthy) { Detail = $"{MostFailures} times in a row: {problem}" });
        }
    }
}
