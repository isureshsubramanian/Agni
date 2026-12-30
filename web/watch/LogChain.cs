using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgniWatch;

public static class LogChain
{
    private const int MaxLine = 32 * 1024;
    private const string Damage = "kept incomplete lines: ";
    internal static ReadOnlySpan<byte> ChainField => ",\"chain\":\""u8;
    internal static ReadOnlySpan<byte> EndInterrupted => "!\n"u8;

    public static long? Check(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream file = LogFile.OpenRead(path);
        return Scan(file).FirstBad;
    }

    public static string? CheckFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (OperatingSystem.IsWindows())
        {
            LogFile.CheckReadable(folder);
        }

        string? link = null;
        string before = "";
        foreach (string name in LogArchive.List(folder).Select(static one => one.Name).Append(LogFile.Name))
        {
            using FileStream file = LogFile.OpenRead(Path.Combine(folder, name));
            ScanResult found = Scan(file);
            if (found.FirstBad is { } line)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{name}: line {line} is damaged.");
            }

            if (link is not null && found.Link != link)
            {
                return $"{name} does not continue {before}. A file between them was changed or removed.";
            }

            link = LogArchive.Link(name, found.Chain);
            before = name;
        }

        return null;
    }

    internal static byte[] Hash(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> body)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(previous);
        hash.AppendData(body);
        hash.AppendData("}"u8);
        return hash.GetHashAndReset();
    }

    internal static ScanResult Scan(Stream file, Action<JsonElement, bool>? visit = null, ScanResult? previous = null,
        bool readUnproven = true, CancellationToken cancellationToken = default)
    {
        file.Position = previous?.End ?? 0;
        using IncrementalHash damage = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        LineReader reader = new(file, damage);
        long number = previous?.Number ?? 0, line = previous?.Lines ?? 0, end = file.Position, lines = line;
        long? firstBad = previous?.RetainedBad, pending = null, retainedBad = firstBad;
        byte[] chain = previous?.Chain ?? new byte[32];
        DateOnly? day = previous?.Day;
        string? link = previous?.Link;
        while (reader.Read() is { } record)
        {
            cancellationToken.ThrowIfCancellationRequested();
            line++;
            using JsonDocument? document = reader.Ended && !reader.TooLong ? Parse(record) : null;
            if (document is null)
            {
                if (reader.Ended && !record.Span.EndsWith("!"u8))
                {
                    VisitRest(reader, readUnproven ? visit : null);
                    return new(number, chain, firstBad ?? line, true, null, false) { End = end, Lines = lines, Link = link, RetainedBad = retainedBad };
                }

                firstBad ??= line;
                pending ??= line;
                if (!reader.TooLong)
                {
                    damage.AppendData(record.Span);
                }

                damage.AppendData(reader.Ended ? "\n"u8 : EndInterrupted);
                continue;
            }

            string? expected = pending.HasValue ? Damage + Convert.ToBase64String(damage.GetHashAndReset()) : null;
            if (!TryRead(document.RootElement, record.Span, number + 1, chain, expected, out byte[] next))
            {
                visit?.Invoke(document.RootElement, false);
                VisitRest(reader, readUnproven ? visit : null);
                return new(number, chain, firstBad ?? line, true, null, false) { End = end, Lines = lines, Link = link, RetainedBad = retainedBad };
            }

            visit?.Invoke(document.RootElement, true);
            retainedBad = firstBad;
            pending = null;
            number++;
            lines = line;
            end = file.Position - reader.Unread;
            chain = next;
            if (number <= 2)
            {
                day ??= DayOf(document.RootElement);
                link ??= LinkOf(document.RootElement);
            }
        }

        string? detail = pending.HasValue ? Damage + Convert.ToBase64String(damage.GetHashAndReset()) : null;
        return new(number, chain, firstBad, false, detail, pending.HasValue && !reader.Ended) { Day = day, Link = link, End = end, Lines = lines, RetainedBad = retainedBad };
    }

    private static void VisitRest(LineReader reader, Action<JsonElement, bool>? visit)
    {
        while (visit is not null && reader.Read() is { } record)
        {
            using JsonDocument? document = reader.Ended && !reader.TooLong ? Parse(record) : null;
            if (document is not null)
            {
                visit(document.RootElement, false);
            }
        }
    }

    private static DateOnly? DayOf(JsonElement root) =>
        root.TryGetProperty("time", out JsonElement time) && time.ValueKind == JsonValueKind.String && time.TryGetDateTimeOffset(out DateTimeOffset at)
            ? DateOnly.FromDateTime(at.UtcDateTime) : null;

    private static string? LinkOf(JsonElement root) =>
        root.TryGetProperty("event", out JsonElement kind) && kind.ValueKind == JsonValueKind.String && kind.ValueEquals(LogLine.EventCode(Events.LogContinues))
            && root.TryGetProperty("detail", out JsonElement detail) && detail.ValueKind == JsonValueKind.String ? detail.GetString() : null;

    private static JsonDocument? Parse(ReadOnlyMemory<byte> record)
    {
        try
        {
            JsonDocument document = JsonDocument.Parse(record);
            if (record.Span.IndexOf("\\ud"u8) < 0 && record.Span.IndexOf("\\uD"u8) < 0 || HasRealText(document.RootElement))
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool HasRealText(JsonElement root)
    {
        try
        {
            return root.ValueKind != JsonValueKind.Object || root.EnumerateObject().All(static one =>
                one.Name.Length >= 0 && (one.Value.ValueKind != JsonValueKind.String || one.Value.GetString() is not null));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryRead(JsonElement root, ReadOnlySpan<byte> record, long number, byte[] previous,
        string? expected, out byte[] chain)
    {
        chain = [];
        int offset = record.Length - ChainField.Length - 66;
        if (offset < 0 || !record.Slice(offset, ChainField.Length).SequenceEqual(ChainField)
            || record[^2] != '"' || record[^1] != '}' || root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("n", out JsonElement n) || n.ValueKind != JsonValueKind.Number
            || !n.TryGetInt64(out long found) || found != number)
        {
            return false;
        }

        bool interrupted = root.TryGetProperty("event", out JsonElement kind)
            && kind.ValueKind == JsonValueKind.String && kind.ValueEquals(LogLine.EventCode(Events.LogInterrupted));
        if (interrupted)
        {
            if (expected is null || !root.TryGetProperty("detail", out JsonElement detail)
                || detail.ValueKind != JsonValueKind.String || !detail.ValueEquals(expected))
            {
                return false;
            }
        }
        else if (expected is not null)
        {
            return false;
        }

        chain = Hash(previous, record[..offset]);
        Span<byte> hex = stackalloc byte[64];
        Encoding.ASCII.GetBytes(Convert.ToHexString(chain), hex);
        return record.Slice(offset + ChainField.Length, hex.Length).SequenceEqual(hex);
    }

    internal sealed record ScanResult(long Number, byte[] Chain, long? FirstBad, bool Refuse, string? DamageDetail, bool NeedsEnd)
    {
        public long? RetainedBad { get; init; }
        public long End { get; init; }
        public long Lines { get; init; }
        public DateOnly? Day { get; init; }
        public string? Link { get; init; }
    }

    private sealed class LineReader(Stream file, IncrementalHash damage)
    {
        private readonly byte[] input = new byte[8192];
        private readonly byte[] line = new byte[MaxLine];
        private int start;
        private int end;

        public int Unread => end - start;
        public bool Ended { get; private set; }
        public bool TooLong { get; private set; }

        public ReadOnlyMemory<byte>? Read()
        {
            int length = 0;
            TooLong = false;
            while (true)
            {
                if (start == end)
                {
                    start = 0;
                    end = file.Read(input);
                    if (end == 0)
                    {
                        return length == 0 ? (ReadOnlyMemory<byte>?)null : line.AsMemory(0, length);
                    }
                }

                ReadOnlySpan<byte> chunk = input.AsSpan(start, end - start);
                int newline = chunk.IndexOf((byte)'\n');
                int take = newline >= 0 ? newline : chunk.Length;
                if (!TooLong && take > line.Length - length)
                {
                    TooLong = true;
                    damage.AppendData(line.AsSpan(0, length));
                }

                if (TooLong && take > 0)
                {
                    damage.AppendData(chunk[..take]);
                    line[0] = chunk[take - 1];
                    length = 1;
                }
                else
                {
                    chunk[..take].CopyTo(line.AsSpan(length));
                    length += take;
                }

                start += take;
                Ended = newline >= 0;
                if (Ended)
                {
                    start++;
                    return line.AsMemory(0, length);
                }
            }
        }
    }
}
