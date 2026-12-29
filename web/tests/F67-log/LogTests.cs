using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agni.TestRunner;
using AgniWatch;

namespace AgniWeb.Tests.Log;

internal static class LogTests
{
    private const string Version = "test";
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [Test]
    private static async Task A_name_cannot_create_a_line_or_field(CancellationToken cancellationToken)
    {
        using Place place = new();
        const string name = "a\r\n{\"event\":\"WEB-0100\"}";
        await WriteAsync(place, new Happening(Events.Answered)
        {
            Who = name,
            Address = "GET /path?query=hidden",
            Detail = new string('x', 600),
        });
        string[] raw = OpenLog.Lines(place.File);
        Check.Equal(1, raw.Length);
        JsonElement entry = Parse(raw[0]);
        Check.Equal("""a\u000D\u000A{"event":"WEB-0100"}""", entry.GetProperty("who").GetString());
        Check.Equal("WEB-0200", entry.GetProperty("event").GetString());
        Check.Equal("GET /path", entry.GetProperty("address").GetString());
        Check.Equal(new string('x', 507) + "[cut]", entry.GetProperty("detail").GetString());
        string time = entry.GetProperty("time").GetString() ?? "";
        Check.True(DateTimeOffset.TryParseExact(time, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out _), "The time must show UTC to milliseconds.");
        using Place approvals = new();
        await using (FileEventLog history = new(approvals.Folder, Version))
        {
            foreach (string reviewer in new[] { "person-1", "person-2" })
            {
                Happening vote = new(Events.ChangeApproved) { Who = reviewer, Request = "proposal", Detail = "program-key" };
                Check.True(await history.RecordApprovalAsync(vote, cancellationToken), reviewer);
                Check.True(!await history.RecordApprovalAsync(new(Events.Answered), cancellationToken), "unrelated event");
            }
        }

        string[] decisions = OpenLog.Lines(approvals.File);
        Check.Equal(2, decisions.Length);
        Check.Equal("WEB-1400", Parse(decisions[0]).GetProperty("event").GetString());
        Check.Equal("person-2", Parse(decisions[1]).GetProperty("who").GetString());
        Check.True(LogChain.Check(approvals.File) is null, "approval chain");
    }

    [Test]
    private static async Task Invisible_characters_have_visible_escapes(CancellationToken cancellationToken)
    {
        using Place place = new();
        const string text = "x\t\u0085\u2028\u2029\u200B\u200D\u202E\u2066\uFEFF\u034F\uD800y\\u202E";
        await WriteAsync(place, new Happening(Events.Answered) { Detail = text });
        JsonElement row = Parse(OpenLog.Text(place.File));
        Check.Equal("""x\u0009\u0085\u2028\u2029\u200B\u200D\u202E\u2066\uFEFF\u034F\uD800y\u005Cu202E""",
            row.GetProperty("detail").GetString());
    }

    [Test]
    private static async Task Keys_are_removed_from_every_text_field(CancellationToken cancellationToken)
    {
        using Place place = new();
        string key = new('a', 64);
        await using (FileEventLog log = new(place.Folder, "version " + key.ToUpperInvariant()))
        {
            log.Write(new Happening(new EventKind(200, key, Weight.Info))
            {
                Request = key,
                Who = "(" + key + ")",
                From = "Bearer " + key,
                Address = "/path/" + key,
                Detail = new string('x', 600) + " " + key,
            });
        }

        JsonElement row = Parse(OpenLog.Text(place.File));
        foreach (string field in new[] { "meaning", "request", "who", "from", "address", "detail", "version" })
        {
            Check.Equal("[removed]", row.GetProperty(field).GetString(), field);
        }

        Secret secret = new(key);
        Check.Equal("[removed]", secret.ToString());
        try
        {
            _ = JsonSerializer.Serialize(secret, SecretTestJson.Default.Secret);
            Check.Fail("A Secret must refuse JSON serialization.");
        }
        catch (NotSupportedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    [Test]
    private static async Task Repeats_are_bounded_and_alarm_and_other_events_pass(CancellationToken cancellationToken)
    {
        using Place place = new();
        Happening refusal = new(Events.NotAllowed) { Who = "a", From = "local", Address = "GET /a", Status = 403 };
        await using (FileEventLog log = new(place.Folder, Version))
        {
            for (int index = 0; index < 10_000; index++)
            {
                log.Write(refusal);
                if (index == 5000)
                {
                    log.Write(refusal with { From = "other" });
                }
            }

            for (int index = 0; index < 7; index++)
            {
                log.Write(refusal with { Kind = Events.ProgramFailed });
            }

            JsonElement[] live = await RowsAsync(place, cancellationToken);
            Check.Equal(7, live.Count(row => Code(row) == "WEB-0900"), "Alarms are immediate");
        }

        JsonElement[] rows = await RowsAsync(place, cancellationToken);
        Check.Equal(14, rows.Length);
        JsonElement summary = rows.Single(row => row.TryGetProperty("times", out _));
        Check.Equal(9_995L, summary.GetProperty("times").GetInt64());
        Check.Equal(1, rows.Count(row => row.GetProperty("from").GetString() == "other"));

        using Place bounded = new();
        await using FileEventLog limited = new(bounded.Folder, Version);
        for (int index = 0; index < 6; index++)
        {
            limited.Write(refusal);
        }

        for (int index = 0; index < 10_000; index++)
        {
            limited.Write(refusal with { Who = index.ToString(CultureInfo.InvariantCulture) });
        }

        await WaitForAsync(() => OpenLog.Lines(bounded.File).Take(10_006).Count() == 10_006, cancellationToken);
        Check.Equal(1L, (await RowsAsync(bounded, cancellationToken)).Single(row => row.TryGetProperty("times", out _))
            .GetProperty("times").GetInt64());

        using Place timed = new();
        Clock clock = new();
        await using FileEventLog windowed = new(timed.Folder, Version, clock);
        for (int index = 0; index < 6; index++)
        {
            windowed.Write(refusal);
        }

        windowed.Write(refusal with { Who = "barrier" });
        await WaitForAsync(() => OpenLog.Lines(timed.File).Length >= 6, cancellationToken);
        clock.Advance(TimeSpan.FromSeconds(9));
        windowed.Write(refusal);
        windowed.Write(refusal with { Who = "second barrier" });
        await WaitForAsync(() => OpenLog.Lines(timed.File).Length >= 7, cancellationToken);
        Check.Equal(7, OpenLog.Lines(timed.File).Length);
        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForAsync(() => OpenLog.Lines(timed.File).Length >= 8, cancellationToken);
        windowed.Write(refusal);
        await windowed.DisposeAsync();
        JsonElement[] timedRows = await RowsAsync(timed, cancellationToken);
        Check.Equal(9, timedRows.Length);
        Check.Equal(2L, timedRows.Single(row => row.TryGetProperty("times", out _)).GetProperty("times").GetInt64());

    }

    [Test]
    private static async Task Chain_reports_the_first_damaged_line(CancellationToken cancellationToken)
    {
        using Place place = new();
        await WriteAsync(place, new Happening(Events.Answered) { Who = "first" },
            new Happening(Events.Answered) { Who = "middle" }, new Happening(Events.Answered) { Who = "last" });
        string[] lines = OpenLog.Lines(place.File);
        Check.Equal<long?>(null, LogChain.Check(place.File));
        byte[] previous = new byte[32];
        foreach (string row in lines)
        {
            int end = row.LastIndexOf(",\"chain\":", StringComparison.Ordinal);
            byte[] bytes = [.. previous, .. Encoding.UTF8.GetBytes(row[..end] + "}")];
            previous = SHA256.HashData(bytes);
            Check.Equal(Convert.ToHexString(previous), Parse(row).GetProperty("chain").GetString());
        }

        (string Name, string Text, long? FirstBad)[] cases =
        [
            ("missing first", lines[1] + "\n" + lines[2] + "\n", 1),
            ("missing middle", lines[0] + "\n" + lines[2] + "\n", 2),
            ("changed text", lines[0] + "\n" + lines[1].Replace("middle", "edited", StringComparison.Ordinal) + "\n" + lines[2] + "\n", 2),
            ("changed bytes", lines[0] + "\n " + lines[1] + "\n" + lines[2] + "\n", 2),
            ("swapped", lines[0] + "\n" + lines[2] + "\n" + lines[1] + "\n", 2),
            ("partial last", lines[0] + "\n" + lines[1] + "\n" + lines[2][..30], 3),
            ("whole tail missing", lines[0] + "\n", null),
        ];
        foreach ((string name, string text, long? firstBad) in cases)
        {
            await File.WriteAllTextAsync(place.File, text, cancellationToken);
            Check.Equal(firstBad, LogChain.Check(place.File), name);
        }
    }

    [Test]
    private static async Task A_torn_line_is_kept_and_the_chain_continues(CancellationToken cancellationToken)
    {
        using Place place = new();
        await WriteAsync(place, new Happening(Events.Started));
        const string torn = "{\"time\":\"interrupted";
        await File.AppendAllTextAsync(place.File, torn, cancellationToken);
        Check.Equal<long?>(2, LogChain.Check(place.File));

        await WriteAsync(place, new Happening(Events.Stopped));
        await WriteAsync(place, new Happening(Events.Started));
        string[] raw = OpenLog.Lines(place.File);
        Check.Equal(5, raw.Length);
        Check.True(raw[1].StartsWith(torn, StringComparison.Ordinal), "The torn bytes must be kept.");
        JsonElement marker = Parse(raw[2]);
        Check.Equal("WEB-0902", Code(marker));
        Check.Equal(2L, marker.GetProperty("n").GetInt64());
        Check.Equal(4L, Parse(raw[4]).GetProperty("n").GetInt64());
        Check.Equal<long?>(2, LogChain.Check(place.File));

        foreach (int zeros in (int[])[1_000, 32 * 1024, 100_000])
        {
            using Place cut = new();
            await WriteAsync(cut, new Happening(Events.Started));
            await File.AppendAllTextAsync(cut.File, new string('\0', zeros), cancellationToken);
            await WriteAsync(cut, new Happening(Events.Stopped));
            await WriteAsync(cut, new Happening(Events.Started));
            string[] after = await File.ReadAllLinesAsync(cut.File, cancellationToken);
            Check.Equal((5, "WEB-0902", 4L), (after.Length, Code(Parse(after[2])), Parse(after[4]).GetProperty("n").GetInt64()), $"{zeros} zero bytes");
        }
    }

    [Test]
    private static async Task A_read_only_folder_causes_one_alarm_and_retries(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            Check.Skip("Windows has no Unix file permissions.");
            return;
        }

        using Place place = new();
        using StringWriter screen = new(CultureInfo.InvariantCulture);
        TextWriter error = Console.Error;
        Console.SetError(screen);
        try
        {
            Clock clock = new();
            await using FileEventLog log = new(place.Folder, Version, clock);
            log.Write(new Happening(Events.ProgramFailed));
            Check.Equal(PrivateFolder, File.GetUnixFileMode(place.Folder));
            Check.Equal(PrivateFile, File.GetUnixFileMode(place.File));
            File.SetUnixFileMode(place.Folder, PrivateFolder & ~UnixFileMode.UserWrite);
            for (int index = 0; index < 6; index++)
            {
                log.Write(new Happening(Events.ProgramFailed));
            }

            Check.Equal(false, log.CanWrite);
            clock.Advance(TimeSpan.FromSeconds(1));
            log.Write(new Happening(Events.ProgramFailed));
            Check.Equal(false, log.CanWrite);
            File.SetUnixFileMode(place.Folder, PrivateFolder);
            log.Write(new Happening(Events.ProgramFailed));
            Check.Equal(false, log.CanWrite, "A request cannot bypass the retry interval");
            clock.Advance(TimeSpan.FromSeconds(1));
            await WaitForAsync(() => log.CanWrite, cancellationToken);
            JsonElement[] rows = await RowsAsync(place, cancellationToken);
            Check.Equal(8L, rows.Single(row => Code(row) == "WEB-0903").GetProperty("times").GetInt64());
            Check.Equal(1, screen.ToString().Split("WEB-0901", StringSplitOptions.None).Length - 1);
        }
        finally
        {
            Console.SetError(error);
            File.SetUnixFileMode(place.Folder, PrivateFolder);
        }

        using Place link = new();
        File.CreateSymbolicLink(link.File, place.File);
        string before = OpenLog.Text(place.File);
        await using (FileEventLog refused = new(link.Folder, Version))
        {
            Check.Equal(false, refused.CanWrite);
        }

        Check.Equal(before, OpenLog.Text(place.File));
        try
        {
            _ = LogChain.Check(link.File);
            Check.Fail("The checker must refuse a symbolic link.");
        }
        catch (IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        Console.SetError(screen);
        try
        {
            await using FileEventLog owner = new(place.Folder, Version);
            await using (FileEventLog second = new(place.Folder, Version))
            {
                Check.Equal(false, second.CanWrite, "Only one writer can own the file");
            }

            File.SetUnixFileMode(place.File, PrivateFile | UnixFileMode.GroupRead);
            owner.Write(new Happening(Events.ProgramFailed));
            Check.Equal(false, owner.CanWrite, "A file open to another user must be refused");
        }
        finally
        {
            Console.SetError(error);
        }

        Console.SetError(screen);
        try
        {
            using Place moved = new();
            await using FileEventLog open = new(moved.Folder, Version);
            IEventLog opened = open;
            opened.Write(new Happening(Events.ProgramFailed));
            Check.Equal(true, opened.CheckNow(), "An untouched log is ready");
            File.Move(moved.File, moved.File + ".old");
            Check.Equal(false, opened.CheckNow(), "A removed log is noticed before a change");
        }
        finally
        {
            Console.SetError(error);
        }

        using Place create = new();
        string above = Path.Combine(create.Folder, "records"), nested = Path.Combine(above, "logs");
        await using FileEventLog fresh = new(nested, Version);
        Check.Equal(true, fresh.CanWrite);
        Check.Equal((PrivateFolder, PrivateFolder), (File.GetUnixFileMode(above), File.GetUnixFileMode(nested)));
        Check.Equal(PrivateFile, File.GetUnixFileMode(Path.Combine(nested, "security.log")));
    }

    [Test]
    private static async Task Two_hundred_writers_leave_whole_lines_and_no_gaps(CancellationToken cancellationToken)
    {
        using Place place = new();
        await using (FileEventLog log = new(place.Folder, Version))
        {
            TaskCompletionSource begin = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task[] writes = [.. Enumerable.Range(0, 200).Select(async index =>
            {
                await begin.Task.WaitAsync(cancellationToken);
                EventKind kind = index % 2 == 0 ? Events.ProgramFailed : Events.Answered;
                string unique = index.ToString(CultureInfo.InvariantCulture);
                log.Write(new Happening(kind) { Request = unique, Who = unique });
            })];
            begin.SetResult();
            await Task.WhenAll(writes);
        }

        JsonElement[] rows = await RowsAsync(place, cancellationToken);
        Check.Equal(200, rows.Length);
        Check.Equal(200, rows.Select(row => row.GetProperty("request").GetString()).Distinct(StringComparer.Ordinal).Count());
        Check.SameItems(Enumerable.Range(1, 200).Select(index => (long)index), rows.Select(row => row.GetProperty("n").GetInt64()));
        Check.Equal<long?>(null, LogChain.Check(place.File));
    }

    [Test]
    private static async Task Every_day_has_its_file_and_old_days_are_deleted(CancellationToken cancellationToken)
    {
        using Place place = new();
        Clock clock = new() { Now = new DateTimeOffset(2026, 1, 30, 23, 59, 59, TimeSpan.Zero) };
        string foreign = Path.Combine(place.Folder, "security-2020-1-1-001.log");
        await File.WriteAllTextAsync(foreign, "not ours", cancellationToken);
        await using (FileEventLog log = new(place.Folder, Version, clock, new LogLimits(3, 1_000_000)))
        {
            for (int day = 0; day < 4; day++)
            {
                log.Write(new Happening(Events.ProgramFailed) { Who = FormattableString.Invariant($"day {day}") });
                clock.Now += TimeSpan.FromDays(1);
            }
        }

        string[] Names() => [.. Directory.GetFiles(place.Folder, "security-2026*").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];
        Check.SameItems(["security-2026-01-30-001.log", "security-2026-01-31-001.log", "security-2026-02-01-001.log"], Names());
        Check.Equal<string?>(null, LogChain.CheckFolder(place.Folder));
        JsonElement[] rows = await RowsAsync(place, cancellationToken);
        Check.SameItems(["WEB-0904", "WEB-0900"], rows.Select(Code));
        Check.Contains("after security-2026-02-01-001.log, chain ", rows[0].GetProperty("detail").GetString()!);

        await using (FileEventLog log = new(place.Folder, Version, clock, new LogLimits(3, 1_000_000)))
        {
            log.Write(new Happening(Events.ProgramFailed) { Who = "after a restart" });
        }

        Check.SameItems(["security-2026-01-31-001.log", "security-2026-02-01-001.log", "security-2026-02-02-001.log"], Names());
        Check.True((await RowsAsync(place, cancellationToken)).Concat((await File.ReadAllLinesAsync(Path.Combine(place.Folder, Names()[^1]), cancellationToken)).Select(Parse)).Any(static row => Code(row) == "WEB-0905"), "deleting is logged");
        Check.True(File.Exists(foreign), "a file with another name stays");
        Check.Equal<string?>(null, LogChain.CheckFolder(place.Folder));

        File.Delete(Path.Combine(place.Folder, "security-2026-02-01-001.log"));
        Check.Contains("security-2026-02-02-001.log does not continue security-2026-01-31-001.log", LogChain.CheckFolder(place.Folder)!);
        File.Delete(place.File);
        await using (FileEventLog log = new(place.Folder, Version, clock, new LogLimits(3, 1_000_000)))
        {
            Check.Equal(true, log.CanWrite, "a stop between two files is repaired");
        }

        Check.Contains("after security-2026-02-02-001.log, chain ", (await RowsAsync(place, cancellationToken))[0].GetProperty("detail").GetString()!);
    }

    [Test]
    private static async Task A_full_log_deletes_nothing_and_refuses_changes_until_there_is_room(CancellationToken cancellationToken)
    {
        using Place place = new();
        using StringWriter screen = new(CultureInfo.InvariantCulture);
        TextWriter error = Console.Error;
        Console.SetError(screen);
        try
        {
            Clock clock = new();
            await using FileEventLog log = new(place.Folder, Version, clock, new LogLimits(90, 100_000));
            int written = 0;
            while (log.CheckNow() && written < 2_000)
            {
                log.Write(new Happening(Events.ProgramFailed) { Detail = "flood" });
                written++;
            }

            FileInfo[] files = [.. new DirectoryInfo(place.Folder).GetFiles("security*.log")];
            Check.True(written < 2_000 && files.Length >= 9, "the space was used up in several files");
            Check.True(files.Sum(static file => file.Length) < 102_000, "the limit holds");
            Check.Equal<string?>(null, LogChain.CheckFolder(place.Folder));
            Check.Contains("log_megabytes", log.Problem);
            Check.Contains("Alarm WEB-0907", screen.ToString());
            Check.Contains("Alarm WEB-0901", screen.ToString());
            log.Write(new Happening(Events.ProgramFailed));
            Check.Equal(false, log.CheckNow());

            using Place elsewhere = new();
            foreach (FileInfo file in files.OrderBy(static file => file.Name, StringComparer.Ordinal).Where(static file => file.Name != "security.log").Take(4))
            {
                file.MoveTo(Path.Combine(elsewhere.Folder, file.Name));
            }

            clock.Advance(TimeSpan.FromSeconds(1));
            Check.Equal(true, log.CheckNow(), "it goes on when there is room");
            Check.True((OpenLog.Text(place.File)).Contains("WEB-0903", StringComparison.Ordinal), "the gap is logged");
            Check.Equal<string?>(null, LogChain.CheckFolder(place.Folder));

            using Place full = new();
            Clock later = new() { Now = new DateTimeOffset(2026, 5, 1, 23, 0, 0, TimeSpan.Zero) };
            string large = Path.Combine(full.Folder, "security-2026-05-01-001.log");
            await File.WriteAllTextAsync(Path.Combine(full.Folder, "security-2020-01-01-001.log"), "old", cancellationToken);
            await File.WriteAllTextAsync(large, new string('x', 100_000), cancellationToken);
            await using (FileEventLog second = new(full.Folder, Version, later, new LogLimits(90, 100_000)))
            {
                Check.Equal(false, second.CanWrite);
                File.Delete(large);
                later.Advance(TimeSpan.FromSeconds(1));
                Check.Equal(true, second.CheckNow(), second.Problem);
            }

            Check.True((await RowsAsync(full, cancellationToken)).Any(static row => Code(row) == "WEB-0905"), "deleting while the log is full is logged later");

            using Place empty = new();
            await using (FileEventLog third = new(empty.Folder, Version, later))
            {
                later.Now += TimeSpan.FromHours(2);
                third.Write(new Happening(Events.ProgramFailed));
                later.Now += TimeSpan.FromDays(1);
                third.Write(new Happening(Events.ProgramFailed));
            }

            Check.True(File.Exists(Path.Combine(empty.Folder, "security-2026-05-02-001.log")), "a file is named after its first line");
        }
        finally
        {
            Console.SetError(error);
        }
    }

    private static async Task WaitForAsync(Func<bool> check, CancellationToken cancellationToken)
    {
        long started = Stopwatch.GetTimestamp();
        while (!check())
        {
            Check.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(7), "The log did not reach the expected state.");
            await Task.Delay(25, cancellationToken);
        }
    }

    private static async Task WriteAsync(Place place, params Happening[] events)
    {
        await using FileEventLog log = new(place.Folder, Version);
        foreach (Happening happening in events)
        {
            log.Write(happening);
        }

        Check.Equal(true, log.CanWrite);
    }

    private static async Task<JsonElement[]> RowsAsync(Place place, CancellationToken cancellationToken) =>
        [.. (OpenLog.Lines(place.File)).Select(Parse)];

    private static JsonElement Parse(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string? Code(JsonElement row) => row.GetProperty("event").GetString();

    private sealed class Clock : TimeProvider
    {
        private long timestamp = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref timestamp);

        public DateTimeOffset? Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now ?? base.GetUtcNow();

        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref timestamp, elapsed.Ticks);
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = PrivateTestFolder.Create("agni-log-");
        public string File => Path.Combine(Folder, "security.log");

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}

[JsonSerializable(typeof(Secret))]
internal sealed partial class SecretTestJson : JsonSerializerContext;
