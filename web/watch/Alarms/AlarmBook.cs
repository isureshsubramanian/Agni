using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmBook
{
    public const string Folder = "alarms";
    public const string Name = "alarms.log";
    public Dictionary<int, Alarm> Latest { get; } = [];
    private readonly List<Alarm> ended = [];
    private readonly Dictionary<int, (Alarm Alarm, EventKind Kind)> pending = [];
    private readonly Queue<Alarm> closures = [];
    private DateOnly copied;

    public DateTimeOffset? Checkpoint { get; private set; }
    public string Gap { get; private set; } = "";
    public string HistoryMark { get; private set; } = "";
    public bool Incomplete { get; private set; }

    public bool HasPending => pending.Count != 0 || closures.Count != 0;

    public HashSet<int> Fresh { get; } = [];

    public void Stage(Alarm alarm, EventKind kind)
    {
        Keep(alarm);
        if (kind == Events.AlarmEnded)
        {
            pending.Remove(alarm.Key);
            closures.Enqueue(alarm);
        }
        else
        {
            Fresh.Add(alarm.Key);
            pending[alarm.Key] = (alarm, kind);
        }
    }

    public bool Save(FileEventLog file, DateOnly today, CancellationToken cancellationToken)
    {
        if (today != copied)
        {
            foreach (Alarm alarm in Latest.Values.Where(static one => one.Open))
            {
                pending.TryAdd(alarm.Key, (alarm, Events.AlarmCounted));
            }
        }

        while (closures.TryPeek(out Alarm? closed))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SaveEntry(file, Events.AlarmEnded, closed))
            {
                return false;
            }

            closures.Dequeue();
        }

        foreach ((Alarm alarm, EventKind kind) in pending.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!SaveEntry(file, kind, alarm))
            {
                return false;
            }

            pending.Remove(alarm.Key);
        }

        copied = today;
        return true;
    }

    private bool SaveEntry(FileEventLog file, EventKind kind, Alarm alarm)
    {
        if (file.WriteAlarm(Entry(kind, alarm)) is not { } mark)
        {
            return false;
        }

        if (!Incomplete)
        {
            HistoryMark = mark;
        }

        return true;
    }

    public void Remember(AlarmBook saved)
    {
        Incomplete = saved.Incomplete;
        HistoryMark = saved.HistoryMark;
    }

    public TailResult Read(string folder, TimeProvider time, CancellationToken cancellationToken, string expected = "", bool wasUnreadable = false)
    {
        DateTimeOffset now = time.GetUtcNow();
        Latest.Clear();
        ended.Clear();
        string path = Path.Combine(folder, Folder);
        string progress = ReadProgress(Path.Combine(path, "watch.state"));
        HistoryMark = expected.Length > 0 ? expected : HistoryMark;
        bool found = HistoryMark.Length == 0;
        AlarmTail tail = new(path, time, Name);
        TailResult result = tail.Read((line, _) =>
        {
            found = found || line.TryGetProperty("chain", out JsonElement chain) && chain.ValueEquals(HistoryMark);
            return Take(line, now);
        }, cancellationToken);
        Incomplete = !found || tail.Gap.Length > 0 || wasUnreadable && result is (TailResult.Whole or TailResult.Missing) && Latest.Count == 0;
        if (Incomplete && HistoryMark.Length == 0 && result is TailResult.Whole or TailResult.Missing)
        {
            HistoryMark = "?";
        }

        if (!Incomplete && result == TailResult.Whole)
        {
            RestoreCoverage(progress);
        }

        return tail.Problem.Length > 0 && result == TailResult.Whole ? TailResult.Broken : result;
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

    public void PullBack(DateTimeOffset now)
    {
        foreach (Alarm alarm in Latest.Values)
        {
            Latest[alarm.Key] = alarm.NotAfter(now);
        }

        for (int at = 0; at < ended.Count; at++)
        {
            ended[at] = ended[at].NotAfter(now);
        }
    }

    public string Coverage()
    {
        StringBuilder rows = new();
        if (HistoryMark.Length > 0)
        {
            rows.Append("history ").Append(HistoryMark).Append('\n');
        }

        foreach (Alarm alarm in Latest.Values)
        {
            if (alarm.Open && alarm.Covered > TimeSpan.Zero && alarm.Mark.Length == 65)
            {
                rows.Append(CultureInfo.InvariantCulture, $"{alarm.Key} {alarm.Covered.Ticks} {alarm.Mark}\n");
            }
        }

        if (rows.Length == 0)
        {
            return "";
        }

        string data = rows.ToString();
        return Checksum(data) + "\n" + data;
    }

    private string ReadProgress(string path)
    {
        try
        {
            using FileStream source = LogFile.OpenRead(path);
            if (source.Length > 1_048_576)
            {
                return "";
            }

            using StreamReader reader = new(source);
            if (!long.TryParse(reader.ReadLine(), CultureInfo.InvariantCulture, out long ticks) || ticks <= 0 || ticks > DateTimeOffset.MaxValue.Ticks)
            {
                return "";
            }

            Checkpoint = new DateTimeOffset(ticks, TimeSpan.Zero);
            Gap = reader.ReadLine() ?? "";
            if (reader.ReadLine() is not { Length: 64 } checksum)
            {
                return "";
            }

            string data = reader.ReadToEnd();
            if (Checksum(data) != checksum)
            {
                return "";
            }

            int end = data.IndexOf('\n');
            if (data.StartsWith("history ", StringComparison.Ordinal) && end > 8)
            {
                string value = data[8..end];
                if (value == "?" || value.Length == 64 && value.All(char.IsAsciiHexDigit))
                {
                    HistoryMark = value;
                }
            }

            return data;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private void RestoreCoverage(string data)
    {
        foreach (string row in data.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (row.Split(' ', 3) is [var id, var duration, { Length: 65 } mark]
                && int.TryParse(id, CultureInfo.InvariantCulture, out int key)
                && Latest.GetValueOrDefault(key) is { Open: true } alarm && alarm.Mark == mark
                && AlarmRules.Of(key).RepeatWindow is { } window
                && long.TryParse(duration, CultureInfo.InvariantCulture, out long ticks) && ticks > 0 && ticks < window.Ticks)
            {
                Keep(alarm with { Covered = TimeSpan.FromTicks(ticks) });
            }
        }
    }

    private static string Checksum(string data) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));

    public static Happening Entry(EventKind kind, Alarm alarm)
    {
        byte[] note = Encoding.UTF8.GetBytes(alarm.Note);
        string kept = Convert.ToBase64String(note.AsSpan(0, Math.Min(note.Length, 180)));
        string text = LogText.Clean(alarm.Text(TimeZoneInfo.Utc));
        return new Happening(kind)
        {
            Who = alarm.ClosedBy,
            Request = alarm.Reason,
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

        string[] fields = AlarmFacts.Text(line, "detail").Split(' ', 8);
        if (fields.Length != 8 || !fields[7].StartsWith("| ", StringComparison.Ordinal) || !int.TryParse(fields[0], CultureInfo.InvariantCulture, out int key) || !Alarm.IsKey(key)
            || !Ticks(fields[1], out DateTimeOffset since) || !Ticks(fields[2], out DateTimeOffset last)
            || !Ticks(fields[5], out DateTimeOffset end) || !long.TryParse(fields[3], CultureInfo.InvariantCulture, out long count)
            || !long.TryParse(fields[4], CultureInfo.InvariantCulture, out long told) || count is < 1 or > Alarm.MaxCount || told < 1 || told > count
            || !TimeOf(line, out _) || last < since || end != default && end < last || (code == "WEB-1012") != (end != default))
        {
            return false;
        }

        Alarm alarm = new(key, since, last, count, told, end == default ? null : end, fields[6]) { ClosedBy = AlarmFacts.Text(line, "who"), Reason = AlarmFacts.Text(line, "request") };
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
            Keep(alarm.NotAfter(now));
        }

        return true;
    }

    internal static void WritePrivate(string path, byte[] content, bool replace = false)
    {
        string next = path + ".next";
        if (replace)
        {
            File.Delete(next);
        }

        using (FileStream file = LogFile.CreatePrivate(next, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None }))
        {
            file.Write(content);
        }

        File.Move(next, path, overwrite: replace);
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
