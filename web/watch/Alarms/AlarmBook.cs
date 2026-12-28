using System.Globalization;
using System.Text;
using System.Text.Json;
using AgniWatch.Live;

namespace AgniWatch.Alarms;

internal sealed class AlarmBook
{
    public const string Folder = "alarms";
    public const string Name = "alarms.log";
    public Dictionary<int, Alarm> Latest { get; } = [];
    private readonly List<Alarm> ended = [];
    private bool ahead;

    public TailResult Read(string folder, TimeProvider time, DateTimeOffset now, CancellationToken cancellationToken)
    {
        TailResult result = ReadEntries(folder, time, now, cancellationToken);
        if (!ahead)
        {
            return result;
        }

        LiveState? live = new LiveFolder(folder).ReadState();
        DateTimeOffset known = live is not null && live.Started <= live.Time && live.Time > now ? live.Time : now;
        new AlarmTail(folder, time).Read((line, _) =>
        {
            if (!TimeOf(line, out DateTimeOffset at))
            {
                return false;
            }

            if (at > known)
            {
                known = at;
            }

            return true;
        }, cancellationToken);

        return known > now ? ReadEntries(folder, time, known, cancellationToken) : result;
    }

    private TailResult ReadEntries(string folder, TimeProvider time, DateTimeOffset now, CancellationToken cancellationToken)
    {
        Latest.Clear();
        ended.Clear();
        ahead = false;
        return new AlarmTail(Path.Combine(folder, Folder), time, Name).Read((line, _) => Take(line, now), cancellationToken);
    }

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

    public static Happening Entry(EventKind kind, Alarm alarm)
    {
        byte[] note = Encoding.UTF8.GetBytes(alarm.Note);
        string kept = Convert.ToBase64String(note.AsSpan(0, Math.Min(note.Length, 180)));
        string text = LogText.Clean(alarm.Text(TimeZoneInfo.Utc));
        return new Happening(kind)
        {
            Detail = FormattableString.Invariant($"{alarm.Key} {alarm.Since.UtcTicks} {alarm.Last.UtcTicks} {alarm.Count} {alarm.Told} {alarm.Ended?.UtcTicks ?? 0} {alarm.Mark} | ~{alarm.Baseline:R} {alarm.Trigger} {alarm.LowSince?.UtcTicks ?? 0} {kept} | {text}"),
        };
    }

    private bool Take(JsonElement line, DateTimeOffset now)
    {
        string code = AlarmFacts.Text(line, "event");
        if (code is not ("WEB-1010" or "WEB-1011" or "WEB-1012" or "WEB-1013"))
        {
            return true;
        }

        DateTimeOffset limit = now.AddTicks(Math.Min(TimeSpan.FromSeconds(10).Ticks, DateTimeOffset.MaxValue.Ticks - now.UtcTicks));
        string[] fields = AlarmFacts.Text(line, "detail").Split(' ', 8);
        if (fields.Length != 8 || !fields[7].StartsWith("| ", StringComparison.Ordinal) || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out int key) || !Alarm.IsKey(key)
            || !Ticks(fields[1], out DateTimeOffset since) || !Ticks(fields[2], out DateTimeOffset last)
            || !Ticks(fields[5], out DateTimeOffset end) || !long.TryParse(fields[3], CultureInfo.InvariantCulture, out long count)
            || !long.TryParse(fields[4], CultureInfo.InvariantCulture, out long told) || count is < 1 or > Alarm.MaxCount || told < 1 || told > count
            || !TimeOf(line, out DateTimeOffset at) || last < since || end != default && end < last || (code == "WEB-1012") != (end != default))
        {
            return false;
        }

        if (at > limit || since > limit || last > limit || end > limit)
        {
            ahead = true;
            return false;
        }

        Alarm alarm = new(key, since, last, count, told, end == default ? null : end, fields[6]);
        if (fields[7].StartsWith("| ~", StringComparison.Ordinal))
        {
            string[] extra = fields[7][3..].Split(' ', 5);
            if (extra.Length != 5 || !extra[4].StartsWith("| ", StringComparison.Ordinal)
                || !double.TryParse(extra[0], CultureInfo.InvariantCulture, out double baseline) || baseline is not (>= 0 and <= 3_900 * Alarm.MaxCount)
                || !long.TryParse(extra[1], CultureInfo.InvariantCulture, out long trigger) || trigger is < 0 or > Alarm.MaxCount
                || !Ticks(extra[2], out DateTimeOffset low))
            {
                return false;
            }

            if (low > limit)
            {
                ahead = true;
                return false;
            }

            try
            {
                alarm = alarm with { Baseline = baseline, Trigger = trigger, LowSince = low == default ? null : low,
                    Note = Encoding.UTF8.GetString(Convert.FromBase64String(extra[3])) };
            }
            catch (FormatException)
            {
                return false;
            }
        }

        if (alarm.Key != Events.LogResumed.Number)
        {
            Keep(alarm);
        }

        return true;
    }

    internal static bool TimeOf(JsonElement line, out DateTimeOffset at)
    {
        at = default;
        return line.TryGetProperty("time", out JsonElement stamp) && stamp.ValueKind == JsonValueKind.String
            && stamp.TryGetDateTimeOffset(out at);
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
