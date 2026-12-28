using System.Buffers;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Alarms;
using AgniWatch.Live;

namespace AgniWeb.Tests.Alarms;

internal static class AlarmTests
{
    [Test]
    private static async Task One_alarm_grows_and_survives_a_restart(CancellationToken cancellationToken)
    {
        using Place place = new();
        Screen screen = new();
        foreach ((int count, int notices, string shown) in new[]
        {
            (1, 1, "1 time."), (3, 0, "4 times."), (30, 1, "34 times."),
        })
        {
            await using AlarmWatch watch = place.Watch(screen);
            screen.Messages.Clear();
            for (int at = 0; at < count; at++)
            {
                place.Add(Events.ProgramFailed, status: 500);
            }

            await watch.PollAsync(cancellationToken);
            Check.Equal(notices, screen.Messages.Count, shown);
            Check.Contains(shown, place.Read(cancellationToken).Single());
        }

        await using (AlarmWatch watch = place.Watch(screen))
        {
            screen.Messages.Clear();
            place.Add(Events.CopyRefused);
            await watch.PollAsync(cancellationToken);
            Check.Contains("private connection", screen.Messages.Single());
            place.Clock.Go(301);
            place.Live();
            await watch.PollAsync(cancellationToken);
            Check.Equal(2, screen.Messages.Count(static one => one.StartsWith("Over since", StringComparison.Ordinal)));
            place.Add(Events.ProgramFailed);
            await watch.PollAsync(cancellationToken);
        }

        IReadOnlyList<string> listed = place.Read(cancellationToken);
        Check.Equal(3, listed.Count);
        Check.Contains("Open since", listed[0]);
        Check.DoesNotContain(Place.Personal, string.Join('\n', screen.Messages.Concat(listed)));
        string saved = OpenLog.Text(place.AlarmFile);
        Check.DoesNotContain(Place.Personal, saved);
        Check.Contains("Tell the website developer when failures began.", saved);
        Check.True(LogChain.Check(place.AlarmFile) is null, "the saved alarms have a whole chain");
    }

    [Test]
    private static async Task Live_problems_open_and_end(CancellationToken cancellationToken)
    {
        foreach ((string trouble, Action<Place> change, string message) in new (string, Action<Place>, string)[]
        {
            ("not started", static one => one.Clock.Go(11), "website is not running"),
            ("stopped", static one => one.Live(stopped: true), "website is not running"),
            ("hung", static one => { one.Add(Events.Started); one.Live(); one.Clock.Go(11); }, "stopped updating"),
            ("not healthy", static one => one.Live(healthy: false), "does not answer its own visit"),
            ("unreadable live file", static one => { one.Live(); File.WriteAllText(one.LiveFile, "{"); }, "could not read the website's live file"),
        })
        {
            using Place place = new();
            Screen screen = new();
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            Check.Equal(0, screen.Messages.Count, trouble);
            change(place);
            await watch.PollAsync(cancellationToken);
            Check.Equal(1, screen.Messages.Count, trouble);
            Check.Contains(message, screen.Messages.Single());
            place.Clock.Go(2);
            place.Live();
            place.Add(Events.Started);
            await watch.PollAsync(cancellationToken);
            Check.True(screen.Messages.Last().StartsWith("Over since", StringComparison.Ordinal), trouble);
        }

        using Place old = new();
        Screen told = new();
        bool? needed = null;
        int asked = 0;
        await using AlarmWatch dotnet = new(old.Folder, "1", told, old.Clock, _ => { asked++; return Task.FromResult(needed); });
        foreach ((bool? answer, int seconds, int messages, int questions) in new (bool?, int, int, int)[]
        {
            (null, 1, 0, 1), (true, 1, 0, 1), (true, 3600, 1, 2), (null, 3600, 1, 3), (false, 3600, 2, 4),
        })
        {
            needed = answer;
            old.Clock.Go(seconds);
            old.Live();
            await dotnet.PollAsync(cancellationToken);
            await dotnet.PollAsync(cancellationToken);
            Check.Equal((messages, questions), (told.Messages.Count(static one => one.Contains("known security problems", StringComparison.Ordinal)), asked), $"{answer} after {seconds} seconds");
        }
    }

    [Test]
    private static async Task A_quiet_log_needs_evidence_of_replies(CancellationToken cancellationToken)
    {
        foreach ((bool serving, bool alreadyServing) in new[] { (false, false), (true, false), (true, true) })
        {
            using Place place = new();
            Screen screen = new();
            await using AlarmWatch watch = place.Watch(screen);
            place.Add(Events.Started);
            place.Live(requests: alreadyServing ? 10 : 0);
            await watch.PollAsync(cancellationToken);
            place.Clock.Go(2);
            place.Live(requests: serving ? 10 : 0);
            await watch.PollAsync(cancellationToken);
            place.Clock.Go(16);
            place.Live(requests: serving ? 15 : 0);
            await watch.PollAsync(cancellationToken);
            Check.Equal(serving ? 1 : 0, screen.Messages.Count);
            if (serving)
            {
                Check.Contains("did not appear", screen.Messages.Single());
                place.Add(Events.Answered, 200);
                await watch.PollAsync(cancellationToken);
                Check.Contains("Over since", screen.Messages.Last());
            }
        }
    }

    [Test]
    private static async Task Surges_need_enough_requests_and_a_clear_difference(CancellationToken cancellationToken)
    {
        foreach ((int hour, int recent, bool alarm) in new[] { (0, 19, false), (0, 20, true), (120, 24, false), (120, 80, true) })
        {
            using Place place = new();
            Screen screen = new();
            foreach (EventKind kind in new[] { Events.NotSignedIn, Events.NoSuchAddress, Events.RequestNotClear })
            {
                if (hour != 0)
                {
                    place.Add(kind, 400, hour);
                }
            }

            place.Clock.Go(600);
            place.Live();
            foreach (EventKind kind in new[] { Events.NotSignedIn, Events.NoSuchAddress, Events.RequestNotClear })
            {
                place.Add(kind, 400, recent);
            }

            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            Check.Equal(alarm ? 3 : 0, screen.Messages.Count, "three refusal families are independent");
            place.Clock.Go(301);
            place.Live();
            await watch.PollAsync(cancellationToken);
            Check.Equal(alarm ? 3 : 0, screen.Messages.Count(static one => one.StartsWith("Over since", StringComparison.Ordinal)));
        }

        foreach ((int sample, int before, int after, bool alarm) in new[] { (20, 0, 15, false), (100, 0, 9, false), (100, 10, 20, false), (100, 1, 20, true) })
        {
            using Place place = new();
            Screen screen = new();
            foreach ((string version, int failures) in new[] { ("one", before), ("two", after) })
            {
                place.Version = version;
                place.Add(Events.Started);
                if (failures > 0)
                {
                    place.Add(Events.Answered, 500, failures);
                }

                place.Add(Events.Answered, 200, sample - failures);
                place.Clock.Go(1);
            }

            place.Live();
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            Check.Equal(alarm, screen.Messages.Any(static one => one.Contains("new version", StringComparison.Ordinal)));
        }
    }

    [Test]
    private static async Task A_bad_log_cannot_speak_for_the_website(CancellationToken cancellationToken)
    {
        foreach (string trouble in new[] { "changed line", "changed interior", "broken link", "missing old part", "link to file", "open to others" })
        {
            if (OperatingSystem.IsWindows() && trouble is "link to file" or "open to others")
            {
                continue;
            }

            using Place place = new();
            place.Add(Events.CopyRefused);
            Screen screen = new();
            await using AlarmWatch watch = place.Watch(screen);
            switch (trouble)
            {
                case "changed line":
                    File.WriteAllText(place.Security, OpenLog.Text(place.Security).Replace("WEB-0800", "WEB-0900", StringComparison.Ordinal));
                    break;
                case "changed interior":
                    place.Add(Events.Answered, 200);
                    place.Add(Events.Answered, 200);
                    await watch.PollAsync(cancellationToken);
                    screen.Messages.Clear();
                    string[] lines = OpenLog.Lines(place.Security);
                    lines[1] = lines[1].Replace("WEB-0200", "WEB-0900", StringComparison.Ordinal);
                    File.WriteAllText(place.Security, string.Join('\n', lines) + "\n");
                    place.Add(Events.Answered, 200);
                    place.Clock.Go(61);
                    place.Live();
                    break;
                case "broken link":
                    place.Rotate();
                    place.Add(Events.CopyRefused);
                    break;
                case "missing old part":
                    string link = place.Rotate();
                    place.Add(Events.LogContinues, detail: link);
                    File.Delete(Directory.GetFiles(place.Folder, "security-*.log").Single());
                    break;
                case "link to file":
                    string other = Path.Combine(place.Folder, "other");
                    File.Move(place.Security, other);
                    File.CreateSymbolicLink(place.Security, other);
                    break;
                case "open to others" when !OperatingSystem.IsWindows():
                    File.SetUnixFileMode(place.Security, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                    break;
            }

            await watch.PollAsync(cancellationToken);
            Check.True(screen.Messages.Any(static one => one.Contains("damaged or cannot be read", StringComparison.Ordinal)), trouble);
            if (trouble != "broken link")
            {
                Check.Equal(1, screen.Messages.Count, trouble);
            }
        }
    }

    [Test]
    private static async Task Each_way_reports_failure_of_the_other(CancellationToken cancellationToken)
    {
        foreach (bool screenFails in new[] { false, true })
        {
            using Place place = new();
            Screen screen = new() { Fails = screenFails };
            string folder = Path.GetDirectoryName(place.AlarmFile) ?? throw new InvalidOperationException();
            if (!screenFails)
            {
                File.WriteAllText(folder, "");
            }

            place.Add(Events.CopyRefused);
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            if (screenFails)
            {
                Check.True(place.Read(cancellationToken).Any(static one => one.Contains("could not show an alarm", StringComparison.Ordinal)), "the file reports the screen failure");
                screen.Fails = false;
            }
            else
            {
                Check.True(screen.Messages.Any(static one => one.Contains("could not save its alarms", StringComparison.Ordinal)), "the screen reports the file failure");
                File.Delete(folder);
            }

            place.Clock.Go(2);
            await watch.PollAsync(cancellationToken);
            Check.True(screen.Messages.Any(static one => one.StartsWith("Over since", StringComparison.Ordinal)), "the delivery problem cleared");
            Check.True(place.Read(cancellationToken).Any(static one => one.Contains("private connection", StringComparison.Ordinal)), "the original alarm was saved");
            if (!OperatingSystem.IsWindows())
            {
                Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(place.AlarmFile));
                Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            }
        }
    }

    [Test]
    private static async Task Rotation_and_large_logs_keep_following_without_recounting(CancellationToken cancellationToken)
    {
        foreach (int megabytes in new[] { 0, 100 })
        {
            using Place place = new();
            Screen screen = new();
            using (FileStream source = place.Open())
            {
                while (source.Position < megabytes * 1024L * 1024)
                {
                    place.AddTo(source, Events.Answered, 200, 1);
                }
            }

            place.Add(Events.CopyRefused);
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            string continued = place.Rotate();
            place.Add(Events.LogContinues, detail: continued);
            place.Add(Events.Started);
            place.Add(Events.CopyRefused);
            place.Add(Events.ProgramFailed);
            await watch.PollAsync(cancellationToken);
            Check.Equal(2, screen.Messages.Count);
            Check.Contains("2 times.", place.Read(cancellationToken).Single(static one => one.Contains("private connection", StringComparison.Ordinal)));
        }
    }

    [Test]
    private static async Task Alarm_commands_use_the_chosen_folder(CancellationToken cancellationToken)
    {
        using Place place = new();
        foreach ((string[] args, int expected, string words) in new (string[], int, string)[]
        {
            (["alarms"], 1, "No saved alarms"),
            (["watch", "--json"], 2, "shows messages as text"),
        })
        {
            using StringWriter text = new();
            int status = await AgniWatch.Tool.Program.RunAsync([.. args, "--log", place.Folder], text, text, place.Clock, cancellationToken);
            Check.Equal(expected, status);
            Check.Contains(words, text.ToString());
        }

        place.Add(Events.CopyRefused);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using StopAfterAlarm screen = new(stop);
        using StringWriter errors = new();
        int watched = await AgniWatch.Tool.Program.RunAsync(["watch", "--log", place.Folder], screen, errors, place.Clock, stop.Token);
        Check.Equal(130, watched);
        Check.Contains("private connection", screen.ToString());

        using StringWriter output = new();
        Check.Equal(0, await AgniWatch.Tool.Program.RunAsync(["alarms", "--json", "--log", place.Folder], output, output, place.Clock, cancellationToken));
        Check.Contains("private connection", output.ToString());
    }

    private sealed class StopAfterAlarm(CancellationTokenSource stop) : StringWriter(System.Globalization.CultureInfo.InvariantCulture)
    {
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken);
            if (buffer.Span.Contains("private connection", StringComparison.Ordinal))
            {
                await stop.CancelAsync();
            }
        }
    }

    private sealed class Screen : IAlarmWay
    {
        public bool Fails { get; set; }
        public List<string> Messages { get; } = [];

        public ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Fails)
            {
                Messages.Add(message);
            }

            return ValueTask.FromResult(!Fails);
        }
    }

    private sealed class Place : IDisposable
    {
        public const string Personal = "planted private value";
        private readonly ArrayBufferWriter<byte> buffer = new();
        private byte[] chain = new byte[32];
        private long number;
        private readonly DateTimeOffset started;

        public Place() => started = Clock.GetUtcNow();

        public string Folder { get; } = PrivateTestFolder.Create("agni-alarms-");
        public Clock Clock { get; } = new();
        public string Version { get; set; } = "one";
        public string Security => Path.Combine(Folder, LogFile.Name);
        public string AlarmFile => Path.Combine(Folder, AlarmBook.Folder, AlarmBook.Name);
        public string LiveFile => Path.Combine(Folder, "live", "now.json");

        public void Dispose() => Directory.Delete(Folder, recursive: true);

        public AlarmWatch Watch(Screen screen) => new(Folder, "watch", screen, Clock);

        public IReadOnlyList<string> Read(CancellationToken cancellationToken)
        {
            (IReadOnlyList<string> alarms, bool damaged) = AlarmWatch.Read(Folder, Clock, utc: false, cancellationToken);
            Check.Equal(false, damaged);
            return alarms;
        }

        public FileStream Open() => LogFile.CreatePrivate(Security, new()
        {
            Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 65536,
        });

        public void Add(EventKind kind, int status = 0, long times = 1, string detail = Personal)
        {
            using FileStream file = Open();
            AddTo(file, kind, status, times, detail);
        }

        public void AddTo(FileStream file, EventKind kind, int status, long times, string detail = Personal)
        {
            LogLine line = new(Clock.GetUtcNow(), kind, Personal, Personal, Personal, Personal, status, 0, detail);
            (byte[] bytes, byte[] next) = line.Encode(buffer, Version, ++number, chain, times);
            file.Write(bytes);
            chain = next;
        }

        public string Rotate()
        {
            string name = LogArchive.NameOf(DateOnly.FromDateTime(started.UtcDateTime), 1);
            File.Move(Security, Path.Combine(Folder, name));
            string link = LogArchive.Link(name, chain);
            chain = new byte[32];
            number = 0;
            return link;
        }

        public void Live(bool stopped = false, bool healthy = true, long requests = 0)
        {
            LiveCount count = LiveCount.None with { Requests = requests, Judged = requests };
            Check.True(new LiveFolder(Folder).Write(new LiveState(Clock.GetUtcNow(), started, Version, stopped, healthy,
                new LiveTarget(100, 99), count, count, count, [], [], [])), "the live file was written");
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long seconds;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 28, 14, 20, 0, TimeSpan.Zero).AddSeconds(seconds);
        public override long GetTimestamp() => seconds;
        public override long TimestampFrequency => 1;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Go(long amount) => seconds += amount;
    }
}
