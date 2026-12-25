namespace Agni.Web;

public sealed record RouteLimits(
    long Body = 1_048_576,
    int Seconds = 30,
    int PerMinute = 300,
    int Rows = 50,
    int Items = 1000)
{
    public static RouteLimits Highest { get; } = new(100_000_000, 300, 3000, 1000, 10_000);

    public bool IsAbove(RouteLimits most) =>
        Body > most.Body || Seconds > most.Seconds || PerMinute > most.PerMinute || Rows > most.Rows || Items > most.Items;

    public bool IsBelowOne() => Body < 0 || Seconds < 1 || PerMinute < 1 || Rows < 1 || Items < 1;
}
