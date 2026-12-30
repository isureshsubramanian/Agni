using System.Diagnostics;

namespace AgniWeb.Front;

internal enum Checks
{
    Request,
    Rate,
    Memory,
    Switches,
    Key,
    Address,
    Access,
    Origin,
    Place,
    Data,
}

internal readonly record struct Taken(string Name, TimeSpan Time, bool Refused);

internal sealed class Proof(Checks? never = null)
{
    public const string Receiving = "receiving the data";
    public const string Waiting = "waiting for a free copy";
    public const string Program = "your program";
    public const string Answer = "check of the answer";
    public const string Switches = "emergency switches";
    public const string Log = "security log";
    public const string Health = "health answer";
    public const string Sending = "sending the answer";

    private static readonly Checks[] Needed = Enum.GetValues<Checks>();

    private readonly HashSet<Checks> passed = [];
    private readonly List<Taken> steps = [];
    private long mark = Stopwatch.GetTimestamp();

    public bool Complete => Needed.All(passed.Contains);

    internal (IReadOnlyDictionary<string, string> Headers, ReadOnlyMemory<byte> Bytes)? Attachment { get; set; }

    public bool WasAsked { get; set; }

    public string? Working { get; set; }

    public IReadOnlyList<Taken> Steps => steps;

    public void Passed(Checks check)
    {
        if (check != never)
        {
            passed.Add(check);
        }

        Step(NameOf(check));
    }

    public void Step(string name, bool refused = false)
    {
        long now = Stopwatch.GetTimestamp();
        steps.Add(new Taken(name, Stopwatch.GetElapsedTime(mark, now), refused));
        mark = now;
    }

    public void Refused()
    {
        Checks[] missing = [.. Needed.Where(check => !passed.Contains(check))];
        Step(Working ?? (missing.Length > 0 ? NameOf(missing[0]) : WasAsked ? Program : Waiting), refused: true);
    }

    private static string NameOf(Checks check) => check switch
    {
        Checks.Request => "request check",
        Checks.Switches => Switches,
        Checks.Rate => "requests a minute",
        Checks.Memory => "memory watch",
        Checks.Key => "key check",
        Checks.Address => "address book",
        Checks.Access => "access rule",
        Checks.Origin => "browser protection",
        Checks.Place => "places at once",
        _ => "data check",
    };
}
