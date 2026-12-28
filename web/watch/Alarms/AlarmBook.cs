using System.Globalization;
using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmBook
{
    public const string Folder = "alarms";
    public const string Name = "alarms.log";
    public Dictionary<int, Alarm> Latest { get; } = [];
    private readonly List<Alarm> ended = [];

    public TailResult Read(string folder, TimeProvider time, CancellationToken cancellationToken) =>
        new AlarmTail(Path.Combine(folder, Folder), time, Name).Read((line, _) => Take(line), cancellationToken);

    public IEnumerable<Alarm> Newest() => Latest.Values.Where(static one => one.Open).OrderByDescending(static one => one.Last)
        .Concat(ended.OrderByDescending(static one => one.Ended)).Take(50);

    public void Keep(Alarm alarm)
    {
        Latest[alarm.Key] = alarm;
        if (!alarm.Open)
        {
            ended.Add(alarm);
            if (ended.Count > 50)
            {
                ended.RemoveAt(0);
            }
        }
    }

    public static Happening Entry(EventKind kind, Alarm alarm) => new(kind)
    {
        Detail = FormattableString.Invariant($"{alarm.Key} {alarm.Since.UtcTicks} {alarm.Last.UtcTicks} {alarm.Count} {alarm.Told} {alarm.Ended?.UtcTicks ?? 0} {alarm.Mark} | {alarm.Text(TimeZoneInfo.Utc)}"),
    };

    private bool Take(JsonElement line)
    {
        string code = AlarmFacts.Text(line, "event");
        if (code is not ("WEB-1010" or "WEB-1011" or "WEB-1012" or "WEB-1013"))
        {
            return true;
        }

        string[] fields = AlarmFacts.Text(line, "detail").Split(' ', 8);
        if (fields.Length != 8 || !fields[7].StartsWith("| ", StringComparison.Ordinal) || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out int key) || !Alarm.IsKey(key)
            || !Ticks(fields[1], out DateTimeOffset since) || !Ticks(fields[2], out DateTimeOffset last)
            || !Ticks(fields[5], out DateTimeOffset end) || !long.TryParse(fields[3], CultureInfo.InvariantCulture, out long count)
            || !long.TryParse(fields[4], CultureInfo.InvariantCulture, out long told) || count < 1 || told < 1
            || last < since || end != default && end < since || (code == "WEB-1012") != (end != default))
        {
            return false;
        }

        Keep(new Alarm(key, since, last, count, told, end == default ? null : end, fields[6]));
        return true;
    }

    private static bool Ticks(string field, out DateTimeOffset time)
    {
        time = default;
        if (!long.TryParse(field, CultureInfo.InvariantCulture, out long ticks) || ticks < 0 || ticks > DateTimeOffset.MaxValue.Ticks)
        {
            return false;
        }

        time = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}
