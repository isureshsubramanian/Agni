using System.Buffers;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Alarms;
using AgniWatch.Dotnet;
using AgniWatch.Live;
using AgniWeb.Tests.Unknown;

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
            place.Clock.Go(1801);
            place.Add(Events.Answered, 200);
            place.Live();
            await watch.PollAsync(cancellationToken);
            Check.Equal(1, screen.Messages.Count(static one => one.StartsWith("Repeat group ended", StringComparison.Ordinal)));
            Check.Contains("The cause remains unconfirmed.", screen.Messages.Last());
            Check.Contains("34 times.", screen.Messages.Last());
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

        foreach ((EventKind kind, EventKind? end, int keep) in new (EventKind, EventKind?, int)[]
        {
            (Events.SwitchFileUnsafe, Events.SwitchFileRestored, 0), (Events.LogNotWritten, Events.LogResumed, 0),
            (Events.NotHealthy, Events.HealthyAgain, 0), (Events.StartRefused, Events.Started, 0),
            (Events.CertificateRenewal, Events.CertificateRenewed, 0), (Events.CertificateRefused, Events.CertificateUsable, 0),
            (Events.CertificateRefused, Events.CertificateRenewed, 0),
            (Events.Crashed, null, 604800), (Events.TrapUsed, null, 604800),
            (Events.CopyRefused, null, 604800), (Events.LogFileMissing, null, 604800),
            (Events.ProgramFailed, null, 1800),
        })
        {
            using Place row = new();
            Screen shown = new();
            await using AlarmWatch watch = row.Watch(shown);
            row.Add(kind);
            await watch.PollAsync(cancellationToken);
            row.Clock.Go(301);
            row.Add(kind);
            await watch.PollAsync(cancellationToken);
            Check.Contains("2 times.", row.Read(cancellationToken).Single(one => one.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase)));
            row.Clock.Go(end is null ? keep - 1 : 301);
            if (end is null)
            {
                row.Add(Events.Answered, 200);
            }

            await watch.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).Single(one => one.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase)));
            if (end is not null)
            {
                row.Add(end, times: end == Events.LogResumed ? null : 1);
                await watch.PollAsync(cancellationToken);
                if (end == Events.HealthyAgain)
                {
                    Check.Contains("Open since", row.Read(cancellationToken).Single(one => one.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase)));
                    row.Live(healthy: false);
                    await watch.PollAsync(cancellationToken);
                    row.Clock.Go(2);
                    row.Live();
                }
            }
            else
            {
                row.Clock.Go(1);
            }

            await watch.PollAsync(cancellationToken);
            string final = row.Read(cancellationToken).Single(one => one.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase));
            Check.Contains(end is null ? "Repeat group ended" : "Over since", final);
            Check.Contains(end is null ? "Last seen at" : end == Events.LogResumed ? "Recording resumed." : "The problem cleared.", final);
        }

        foreach ((string scenario, int shift) in new[]
        {
            ("earlier", -3), ("equal", -2), ("before restart", -1), ("future", 1), ("far future", 45),
            ("clock jump", 60), ("rollback", -60), ("unfinished", 0), ("silent", 0), ("pending", 0),
        })
        {
            using Place row = new();
            Screen shown = new();
            string[] History(EventKind kind) => row.Read(cancellationToken)
                .Where(line => line.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase))
                .Select(static line => line.Split(' ')[0]).ToArray();
            await using (AlarmWatch watch = row.Watch(shown))
            {
                row.Add(Events.CertificateRenewal);
                row.Add(Events.CertificateRefused);
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(scenario == "silent" ? 604801 : 2);
                if (scenario is "before restart" or "silent")
                {
                    row.Add(Events.Started);
                }

                if (scenario == "pending")
                {
                    row.Add(Events.CertificateRenewal);
                    row.Add(Events.CertificateRefused);
                }

                if (scenario != "silent")
                {
                    row.Clock.Set(shift);
                    if (scenario == "rollback")
                    {
                        await watch.PollAsync(cancellationToken);
                        row.Clock.Go(3);
                    }

                    row.Add(Events.CertificateRenewed);
                    if (scenario is not ("clock jump" or "rollback"))
                    {
                        row.Clock.Set(-shift);
                    }
                }

                if (scenario == "unfinished")
                {
                    await File.AppendAllTextAsync(row.Security, "{", cancellationToken);
                }

                await watch.PollAsync(cancellationToken);
                Check.SameItems(["Open"], History(Events.CertificateRenewal));
                Check.SameItems(["Open"], History(Events.CertificateRefused));
                if (scenario == "unfinished")
                {
                    byte[] bytes = await File.ReadAllBytesAsync(row.Security, cancellationToken);
                    await File.WriteAllBytesAsync(row.Security, bytes[..^1], cancellationToken);
                }
            }

            row.Clock.Go(61);
            row.Add(Events.Started);
            await using AlarmWatch resumed = row.Watch(shown);
            await resumed.PollAsync(cancellationToken);
            Check.SameItems(["Open"], History(Events.CertificateRenewal));
            Check.SameItems(["Open"], History(Events.CertificateRefused));
            row.Clock.Go(2);
            row.Add(Events.CertificateUsable);
            row.Clock.Go(2);
            row.Add(Events.CertificateRefused);
            await resumed.PollAsync(cancellationToken);
            Check.SameItems(["Open"], History(Events.CertificateRenewal));
            Check.SameItems(["Open", "Over"], History(Events.CertificateRefused));
            row.Clock.Go(2);
            row.Add(Events.CertificateRenewed);
            await resumed.PollAsync(cancellationToken);
            Check.SameItems(["Over"], History(Events.CertificateRenewal));
            Check.SameItems(["Over", "Over"], History(Events.CertificateRefused));
            Check.DoesNotContain(Place.Personal, OpenLog.Text(row.AlarmFile));
        }

        foreach ((EventKind kind, int window, int earned) in new[]
        {
            (Events.ProgramFailed, 1_800, 1_200), (Events.TrapUsed, 7 * 86_400, 6 * 86_400),
        })
        {
            foreach (string disturbance in new[] { "restart", "absent", "interrupted", "loss", "sleep", "jump", "repeat", "legacy", "damaged checkpoint" })
            {
                using Place row = new();
                Screen shown = new();
                string Summary() => row.Read(cancellationToken).Single(line => line.Contains(kind.Meaning, StringComparison.OrdinalIgnoreCase));
                row.Add(kind, times: 3);
                await using (AlarmWatch watch = row.Watch(shown))
                {
                    await watch.PollAsync(cancellationToken);
                    row.Clock.Go(earned);
                    row.Add(Events.Answered, 200);
                    await watch.PollAsync(cancellationToken);
                    Check.Contains("Open since", Summary());
                    if (disturbance is "absent" or "interrupted")
                    {
                        byte[] good = await File.ReadAllBytesAsync(row.Security, cancellationToken);
                        if (disturbance == "absent")
                        {
                            File.Move(row.Security, row.Security + ".away");
                        }
                        else
                        {
                            await File.AppendAllTextAsync(row.Security, "{", cancellationToken);
                        }

                        row.Clock.Go(2);
                        await watch.PollAsync(cancellationToken);
                        if (disturbance == "absent")
                        {
                            File.Move(row.Security + ".away", row.Security);
                        }

                        await File.WriteAllBytesAsync(row.Security, good, cancellationToken);
                    }

                    if (disturbance is "absent" or "interrupted" or "loss" or "sleep" or "jump")
                    {
                        if (disturbance == "jump")
                        {
                            row.Clock.Set(window);
                        }
                        else
                        {
                            row.Clock.Go(window);
                        }

                        if (disturbance == "loss")
                        {
                            row.Add(Events.LogResumed, times: 5);
                        }

                        await watch.PollAsync(cancellationToken);
                        Check.Contains("Open since", Summary());
                    }
                }

                string progress = Path.Combine(row.Folder, AlarmBook.Folder, "watch.state");
                if (disturbance is "legacy" or "damaged checkpoint")
                {
                    string[] lines = await File.ReadAllLinesAsync(progress, cancellationToken);
                    await File.WriteAllLinesAsync(progress, disturbance == "legacy" ? lines[..2] : [.. lines, "broken"], cancellationToken);
                }

                row.Clock.Go(window + 1);
                row.Add(disturbance == "repeat" ? kind : Events.Answered);
                await using AlarmWatch resumed = row.Watch(shown);
                await resumed.PollAsync(cancellationToken);
                Check.Contains("Open since", Summary());
                int remaining = disturbance is "legacy" or "damaged checkpoint" or "repeat" ? window : window - earned;
                row.Clock.Go(remaining - 1);
                row.Add(Events.Answered, 200);
                await resumed.PollAsync(cancellationToken);
                Check.Contains("Open since", Summary());
                row.Clock.Go(1);
                await resumed.PollAsync(cancellationToken);
                string ended = Summary();
                Check.Contains("Repeat group ended", ended);
                Check.Contains(disturbance == "repeat" ? "4 times." : "3 times.", ended);
                Check.Contains(window == 1_800 ? "30 minutes of verified records" : "7 days of verified records", ended);
                Check.DoesNotContain("problem cleared", ended);
                Check.Equal(1, shown.Messages.Count(static line => line.StartsWith("Repeat group ended", StringComparison.Ordinal)), disturbance);
            }
        }

        foreach ((bool? room, bool repeat) in new (bool?, bool)[] { (null, false), (false, true), (true, true) })
        {
            using Place row = new();
            Screen shown = new();
            await using (AlarmWatch watch = row.Watch(shown))
            {
                row.Clock.Go(2);
                row.Add(Events.LogNearlyFull);
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(2);
                row.Add(Events.LogDeleted);
                row.Live(logRoom: room);
                if (repeat)
                {
                    row.Add(Events.LogNearlyFull);
                }

                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", shown.Messages.Single());
                Check.Contains(repeat ? "2 times." : "1 time.", row.Read(cancellationToken).Single());
            }

            shown.Startup.Clear();
            await using AlarmWatch restarted = row.Watch(shown);
            await restarted.PollAsync(cancellationToken);
            Check.Contains("Still open.", shown.Startup.Single());
            row.Clock.Set(-3);
            row.Live(logRoom: true);
            row.Clock.Set(3);
            row.Clock.Go(2);
            await restarted.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).Single());
            Check.Equal(1, shown.Messages.Count);

            row.Clock.Go(2);
            row.Live(logRoom: true);
            await restarted.PollAsync(cancellationToken);
            Check.Contains("The problem cleared.", row.Read(cancellationToken).Single());
            row.Clock.Go(2);
            row.Add(Events.LogNearlyFull);
            await restarted.PollAsync(cancellationToken);
            Check.SameItems(["Open", "Over", "Open"], shown.Messages.Select(static message => message.Split(' ')[0]));
            Check.SameItems(["Open", "Over"], row.Read(cancellationToken).Select(static message => message.Split(' ')[0]));
        }

        foreach (string scenario in new[] { "earlier", "equal", "future", "invalid count", "restart", "no space", "reply", "offline", "unfinished", "again" })
        {
            using Place row = new();
            Screen shown = new();
            string[] WriterHistory() => row.Read(cancellationToken)
                .Where(line => line.Contains(Events.LogNotWritten.Meaning, StringComparison.OrdinalIgnoreCase)).ToArray();
            await using (AlarmWatch watch = row.Watch(shown))
            {
                row.Add(Events.Started);
                row.Clock.Go(3);
                row.Add(Events.LogNotWritten);
                await watch.PollAsync(cancellationToken);
                Check.Contains("cannot confirm that recording has resumed", WriterHistory().Single());
                row.Clock.Go(2);
                switch (scenario)
                {
                    case "earlier" or "equal" or "future" or "invalid count":
                        long offset = scenario switch { "earlier" => -3, "equal" => -2, "future" => 45, _ => 0 };
                        row.Clock.Set(offset);
                        row.Add(Events.LogResumed, times: scenario == "invalid count" ? -1 : 0);
                        row.Clock.Set(-offset);
                        break;
                    case "unfinished":
                        row.Add(Events.LogResumed, times: 0);
                        await File.AppendAllTextAsync(row.Security, "{", cancellationToken);
                        break;
                    default:
                        row.Add(Events.Started);
                        if (scenario is "reply" or "no space")
                        {
                            row.Clock.Go(1);
                            row.Add(Events.Answered, 200);
                        }

                        row.Live(logRoom: scenario != "no space");
                        break;
                }

                await watch.PollAsync(cancellationToken);
                string first = WriterHistory().Single();
                Check.True(first.StartsWith(scenario == "reply" ? "Over since" : "Open since", StringComparison.Ordinal), scenario);
                if (scenario == "reply")
                {
                    Check.Contains("Recording resumed.", first);
                    continue;
                }

                if (scenario == "unfinished")
                {
                    byte[] bytes = await File.ReadAllBytesAsync(row.Security, cancellationToken);
                    await File.WriteAllBytesAsync(row.Security, bytes[..^1], cancellationToken);
                }

                row.Clock.Go(2);
                row.Add(Events.LogResumed, times: 7);
                if (scenario == "again")
                {
                    row.Clock.Go(2);
                    row.Add(Events.LogNotWritten);
                }

                if (scenario != "offline")
                {
                    await watch.PollAsync(cancellationToken);
                }
            }

            await using AlarmWatch resumed = row.Watch(shown);
            await resumed.PollAsync(cancellationToken);
            string[] history = WriterHistory();
            Check.Equal(scenario == "again" ? 2 : 1, history.Length, scenario);
            Check.Contains("Recording resumed. The writer reported 7 lost events.", history[^1]);
            Check.Equal(1, shown.Messages.Count(static message => message.Contains("7 events were lost", StringComparison.Ordinal)), scenario);
            if (scenario == "again")
            {
                Check.Contains("Open since", history[0]);
            }
        }

        foreach (long? lost in new long?[] { null, 17 })
        {
            using Place row = new();
            Screen shown = new();
            await using AlarmWatch watch = row.Watch(shown);
            row.Add(Events.LogResumed, times: lost);
            await watch.PollAsync(cancellationToken);
            Check.Equal(0, row.Read(cancellationToken).Count);
            Check.Equal(lost is null ? 0 : 1, shown.Messages.Count);
            if (lost is not null)
            {
                Check.Contains("17 events were lost", shown.Messages.Single());
            }
        }

        foreach ((int age, int alarms) in new[] { (86400, 1), (86401, 0) })
        {
            using Place old = new();
            old.Add(Events.CopyRefused);
            old.Clock.Go(age);
            old.Live();
            await using AlarmWatch first = old.Watch(new());
            await first.PollAsync(cancellationToken);
            Check.Equal(alarms, old.Read(cancellationToken).Count);
        }

        using Place weekend = new();
        weekend.Add(Events.Started);
        await using (AlarmWatch friday = weekend.Watch(new Screen()))
        {
            await friday.PollAsync(cancellationToken);
        }

        weekend.Clock.Go(3600);
        weekend.Add(Events.TrapUsed);
        weekend.Add(Events.ProgramFailed, times: 1000);
        weekend.Add(Events.SwitchFileUnsafe);
        weekend.Clock.Go(120);
        weekend.Add(Events.Started);
        weekend.Clock.Go(3 * 86_400);
        Screen monday = new();
        await using AlarmWatch back = weekend.Watch(monday);
        await back.PollAsync(cancellationToken);
        Check.Equal(1, monday.Messages.Count(static one => one.Contains("trap key", StringComparison.Ordinal) && one.StartsWith("Open since", StringComparison.Ordinal)), string.Join('\n', monday.Messages));
        Check.Contains("Open since", monday.Messages.Single(static one => one.Contains("program failed", StringComparison.Ordinal)));
        Check.True(AlarmWatch.Read(weekend.Folder, weekend.Clock, false, cancellationToken).Alarms.Any(static one => one.StartsWith("Open", StringComparison.Ordinal) && one.Contains("switch file", StringComparison.Ordinal)), "a later start alone does not end it");
        weekend.Clock.Go(120);
        weekend.Add(Events.TrapUsed);
        await back.PollAsync(cancellationToken);
        Check.Contains("became worse", monday.Messages.Last());
    }

    [Test]
    private static async Task Live_problems_open_and_end(CancellationToken cancellationToken)
    {
        foreach ((string trouble, Action<Place> change, string message) in new (string, Action<Place>, string)[]
        {
            ("not started", static one => one.Clock.Go(11), "cannot confirm that the website is running"),
            ("stopped", static one => one.Live(stopped: true), "A website stop was recorded"),
            ("asked to stop", static one => { one.Add(Events.AskedToStop); one.Clock.Go(11); }, "cannot confirm that the website is running"),
            ("proper stop", static one => one.Add(Events.Stopped), "A website stop was recorded"),
            ("hung", static one => { one.Add(Events.Started); one.Live(); one.Clock.Go(11); }, "No recent sign of progress"),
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
            if (trouble is "stopped" or "proper stop")
            {
                for (int elapsed = 0; elapsed < 30; elapsed += 2)
                {
                    Check.Equal(0, screen.Messages.Count, trouble);
                    place.Clock.Go(2);
                    await watch.PollAsync(cancellationToken);
                }
            }

            for (int elapsed = 0; trouble == "hung" && elapsed < 10; elapsed += 2)
            {
                Check.Equal(0, screen.Messages.Count, "one look at an old sign of life proves nothing");
                place.Clock.Go(2);
                await watch.PollAsync(cancellationToken);
            }

            Check.Equal(1, screen.Messages.Count, trouble);
            if (trouble is "stopped" or "asked to stop" or "proper stop" or "not started" or "hung")
            {
                Check.DoesNotContain("1 time", screen.Messages.Single());
            }
            Check.Contains(message, screen.Messages.Single());
            if (trouble is "asked to stop" or "not started")
            {
                Check.DoesNotContain("stop was recorded", screen.Messages.Single());
                Check.DoesNotContain("Visitors cannot use it", screen.Messages.Single());
            }
            place.Clock.Go(2);
            place.Live();
            place.Add(Events.Started);
            await watch.PollAsync(cancellationToken);
            Check.True(screen.Messages.Last().StartsWith("Over since", StringComparison.Ordinal), trouble);
        }

        foreach (string scenario in new[] { "start only", "old report", "future report", "late reply", "future reply",
            "unrelated status", "damaged log", "served reply", "restart", "recurrence" })
        {
            using Place row = new();
            Screen shown = new();
            string[] Availability() => row.Read(cancellationToken)
                .Where(static line => line.Contains("cannot confirm that the website is running", StringComparison.Ordinal)).ToArray();
            row.Add(Events.Stopped);
            await using (AlarmWatch watch = row.Watch(shown))
            {
                for (int tick = 0; tick <= 15; tick++)
                {
                    await watch.PollAsync(cancellationToken);
                    row.Clock.Go(2);
                }

                Check.Contains("A website stop was recorded", Availability().Single());
                if (scenario is "start only" or "restart")
                {
                    row.Add(Events.Started);
                }
                else if (scenario is "old report" or "future report")
                {
                    long offset = scenario == "old report" ? -18 : 60;
                    row.Clock.Set(offset);
                    row.Live();
                    row.Clock.Set(-offset);
                }
                else
                {
                    long offset = scenario switch { "late reply" => -22, "future reply" => 5, _ => 0 };
                    row.Clock.Set(offset);
                    row.Add(scenario == "unrelated status" ? Events.VisitorLeft : Events.Answered, 200);
                    row.Clock.Set(-offset);
                    if (scenario == "damaged log")
                    {
                        await File.AppendAllTextAsync(row.Security, "{", cancellationToken);
                    }
                }

                await watch.PollAsync(cancellationToken);
                bool recovered = scenario is "served reply" or "recurrence";
                Check.True(Availability().Single().StartsWith(recovered ? "Over since" : "Open since", StringComparison.Ordinal), scenario);
                if (scenario == "recurrence")
                {
                    row.Clock.Go(2);
                    row.Add(Events.Stopped);
                    for (int tick = 0; tick <= 15; tick++)
                    {
                        await watch.PollAsync(cancellationToken);
                        row.Clock.Go(2);
                    }

                    Check.SameItems(["Open", "Over"], Availability().Select(static line => line.Split(' ')[0]));
                }
            }

            if (scenario == "restart")
            {
                row.Add(Events.Answered, 200);
                row.Live();
                await using AlarmWatch resumed = row.Watch(shown);
                await resumed.PollAsync(cancellationToken);
                Check.Contains("Open since", Availability().Single());
                row.Clock.Go(2);
                row.Live();
                await resumed.PollAsync(cancellationToken);
                Check.Contains("observed new website activity", Availability().Single());
            }
        }

        foreach (bool reportStop in new[] { false, true })
        {
            using Place row = new();
            Screen shown = new();
            row.Add(Events.Started);
            row.Clock.Go(3);
            if (reportStop)
            {
                row.Live(stopped: true);
            }
            else
            {
                row.Add(Events.Stopped);
            }

            await using AlarmWatch watch = row.Watch(shown);
            for (int tick = 0; tick <= 15; tick++)
            {
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(2);
            }

            row.Live();
            await watch.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).Single());
            row.Clock.Go(2);
            var current = row.Clock.GetUtcNow();
            Check.True(new LiveFolder(row.Folder).Write(new LiveState(current, current, row.Version, false, true,
                new(100, 99), LiveCount.None, LiveCount.None, LiveCount.None, [], [], [])), "new site run");
            await watch.PollAsync(cancellationToken);
            Check.Contains("observed new website activity", row.Read(cancellationToken).Single());
        }

        foreach (bool restart in new[] { false, true })
        {
            using Place row = new();
            Screen shown = new();
            row.Live();
            await using (AlarmWatch watch = row.Watch(shown))
            {
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(11);
                await watch.PollAsync(cancellationToken);
                Check.Contains("No recent sign of progress", shown.Messages.Single());
            }

            await using (AlarmWatch watch = row.Watch(shown))
            {
                row.Clock.Go(2);
                row.Add(Events.Stopped);
                row.Live(stopped: true);
                for (int tick = 0; tick <= 15; tick++)
                {
                    await watch.PollAsync(cancellationToken);
                    row.Clock.Go(2);
                }

                if (restart)
                {
                    row.Add(Events.Started);
                    await watch.PollAsync(cancellationToken);
                }
            }

            IReadOnlyList<string> history = row.Read(cancellationToken);
            Check.Contains("A website stop was recorded", history.Single(static line => line.StartsWith("Open since", StringComparison.Ordinal)));
            Check.Contains("The website stopped.", history.Single(static line => line.StartsWith("Over since", StringComparison.Ordinal)));
            Check.DoesNotContain("The problem cleared", string.Join(' ', shown.Messages.Concat(history)));
        }

        foreach (string activity in new[] { "visitor", "failed visit", "site restart", "old recovery message" })
        {
            using Place row = new();
            Screen shown = new();
            DateTimeOffset run = row.Clock.GetUtcNow();
            long previous = activity == "site restart" ? 2 : 1;
            LiveFolder live = new(row.Folder);
            void Report(bool healthy, long successes, long refusals)
            {
                LiveStep visit = new(LiveStep.OwnVisit, successes + refusals, refusals, 5, 1);
                Check.True(live.Write(new LiveState(row.Clock.GetUtcNow(), run, "one", false, healthy, new(100, 99),
                    LiveCount.None, LiveCount.None, LiveCount.None, [], [visit], [])), activity);
            }

            row.Add(Events.Started);
            await using (AlarmWatch watch = row.Watch(shown))
            {
                Report(true, 1, 0);
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(2);
                row.Add(Events.NotHealthy);
                Report(false, 1, 3);
                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", row.Read(cancellationToken).Single());
                row.Clock.Go(2);
                if (activity == "site restart")
                {
                    run = row.Clock.GetUtcNow();
                    row.Add(Events.Started);
                }
                else if (activity == "old recovery message")
                {
                    row.Add(Events.HealthyAgain, detail: "");
                }
                else
                {
                    row.Add(Events.Answered, 200);
                }

                Report(true, previous, activity == "failed visit" ? 4 : 3);
                await watch.PollAsync(cancellationToken);
                Check.Equal(1, shown.Messages.Count, activity);
            }

            await using AlarmWatch restarted = row.Watch(shown);
            await restarted.PollAsync(cancellationToken);
            row.Clock.Go(2);
            Report(true, previous, 4);
            await restarted.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).Single());
            row.Clock.Go(2);
            Report(true, previous + 1, 4);
            await restarted.PollAsync(cancellationToken);
            Check.Contains("Over since", row.Read(cancellationToken).Single());
            Check.Equal(2, shown.Messages.Count, activity);
        }

        foreach (string evidence in new[] { "live", "log", "both", "live failure then log", "recurrence", "earlier", "same time", "future", "previous run", "stale", "delayed log" })
        {
            using Place row = new();
            Screen shown = new();
            LiveMeter meter = new([], new(100, 99), "one", row.Clock);
            LiveFolder live = new(row.Folder);
            row.Add(Events.Started);
            meter.Step(LiveStep.OwnVisit, TimeSpan.Zero, refused: false);
            await using (AlarmWatch watch = row.Watch(shown))
            {
                await watch.PollAsync(cancellationToken);
                row.Clock.Go(2);
                if (evidence != "live failure then log")
                {
                    row.Add(Events.NotHealthy);
                }

                meter.Step(LiveStep.OwnVisit, TimeSpan.Zero, refused: true);
                Check.True(live.Write(meter.Now(false, false)), evidence);
                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", row.Read(cancellationToken).Single());
            }

            DateTimeOffset failure = row.Clock.GetUtcNow();
            row.Clock.Go(2);
            if (evidence is "log" or "both" or "live failure then log" or "recurrence" or "delayed log")
            {
                if (evidence == "delayed log")
                {
                    row.Clock.Set(-3);
                }

                row.Add(Events.HealthyAgain, detail: Events.ConfirmedOwnVisit);
                if (evidence == "delayed log")
                {
                    row.Clock.Set(3);
                }
            }

            if (evidence is "log" or "live failure then log" or "delayed log")
            {
                File.Delete(row.LiveFile);
            }
            else
            {
                if (evidence != "earlier")
                {
                    meter.Step(LiveStep.OwnVisit, TimeSpan.Zero, refused: false);
                }

                LiveState report = meter.Now(true, false);
                Check.True(live.Write(evidence switch
                {
                    "same time" => report with { LastSuccessfulCheck = failure },
                    "future" => report with { LastSuccessfulCheck = report.Time.AddSeconds(1) },
                    "previous run" => report with { Started = report.Time, LastSuccessfulCheck = report.Time.AddSeconds(-1) },
                    _ => report,
                }), evidence);
            }

            if (evidence == "recurrence")
            {
                row.Clock.Go(2);
                row.Add(Events.NotHealthy);
            }
            else if (evidence == "stale")
            {
                row.Clock.Go(11);
            }

            bool recovered = evidence is "live" or "log" or "both" or "live failure then log" or "recurrence";
            string[] expected = evidence == "recurrence" ? ["Open", "Over"] : [recovered ? "Over" : "Open"];
            for (int restart = 0; restart < 2; restart++)
            {
                await using AlarmWatch replay = row.Watch(shown);
                await replay.PollAsync(cancellationToken);
                Check.SameItems(expected, row.Read(cancellationToken).Select(static entry => entry.Split(' ')[0]));
                Check.Equal(recovered ? 1 : 0, shown.Messages.Count(static entry => entry.StartsWith("Over since", StringComparison.Ordinal)), evidence);
            }
        }

        foreach (bool unreadable in new[] { false, true })
        {
            using Place row = new();
            Screen shown = new();
            await using (AlarmWatch watch = row.Watch(shown))
            {
                row.Clock.Go(11);
                await watch.PollAsync(cancellationToken);
                Check.Contains("cannot confirm that the website is running", shown.Messages.Single());
            }

            shown.Messages.Clear();
            await using AlarmWatch restarted = row.Watch(shown);
            if (unreadable)
            {
                row.Live();
                File.WriteAllText(row.LiveFile, "{");
            }

            await restarted.PollAsync(cancellationToken);
            Check.Equal(true, shown.Startup.Any(static one => one.Contains("cannot confirm that the website is running", StringComparison.Ordinal)));
            Check.Contains("Open since", row.Read(cancellationToken).Single(static one => one.Contains("cannot confirm that the website is running", StringComparison.Ordinal)));
            row.Clock.Go(2);
            row.Live();
            await restarted.PollAsync(cancellationToken);
            Check.Contains("Over since", row.Read(cancellationToken).Single(static one => one.Contains("cannot confirm that the website is running", StringComparison.Ordinal)));
        }

        foreach (string source in new[] { "live", "log" })
        {
            using Place row = new();
            row.Add(Events.Started);
            await using AlarmWatch watch = row.Watch(new());
            async Task LookAsync(int seconds, CancellationToken stop)
            {
                row.Clock.Go(seconds);
                row.Live();
                await watch.PollAsync(stop);
            }

            string Mismatch() => row.Read(cancellationToken).Single(static line => line.Contains("Record times disagree", StringComparison.Ordinal));
            row.Clock.Set(60);
            await LookAsync(2, cancellationToken);
            row.Clock.Set(-60);
            await LookAsync(2, cancellationToken);
            Check.Contains("Open since", Mismatch());
            Check.DoesNotContain("was set back", Mismatch());
            await LookAsync(1800, cancellationToken);
            Check.Contains("Open since", Mismatch());
            for (int seconds = 0; seconds < 900; seconds += 10)
            {
                await LookAsync(10, cancellationToken);
            }

            row.Clock.Set(3600);
            await LookAsync(2, cancellationToken);
            Check.Contains("Open since", Mismatch());
            for (int seconds = 0; seconds < 1790; seconds += 10)
            {
                await LookAsync(10, cancellationToken);
            }

            await LookAsync(9, cancellationToken);
            Check.Contains("Open since", Mismatch());
            if (source == "log")
            {
                row.Clock.Set(-30);
                row.Add(Events.Answered, 200);
                row.Clock.Set(30);
                row.Clock.Go(1);
                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", Mismatch());
                row.Clock.Go(2);
                row.Add(Events.Answered, 200);
                await watch.PollAsync(cancellationToken);
            }
            else
            {
                await LookAsync(1, cancellationToken);
            }

            Check.Contains("Over since", Mismatch());
            Check.Contains("30 minutes of observation", Mismatch());
            Check.Contains("correct time is still unknown", Mismatch());
        }

        foreach (bool futureLive in new[] { false, true })
        {
            using Place row = new();
            Screen shown = new();
            row.Add(Events.Started);
            row.Clock.Go(60);
            if (futureLive)
            {
                row.Live();
            }
            else
            {
                row.Add(Events.Answered, 200);
                row.Add(Events.CopyRefused);
            }

            row.Clock.Go(-60);
            if (!futureLive)
            {
                row.Live();
            }

            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            await watch.PollAsync(cancellationToken);
            Check.Equal(1, shown.Messages.Count(static one => one.Contains("Record times disagree with the computer clock", StringComparison.Ordinal)),
                string.Join(' ', shown.Messages));
            IReadOnlyList<string> running = row.Read(cancellationToken);
            Check.Equal(futureLive ? 1 : 2, running.Count);
            Check.Equal(false, running.Any(static one => one.Contains("cannot confirm that the website is running", StringComparison.Ordinal)));
            row.Clock.Go(60);
            row.Live();
            await watch.PollAsync(cancellationToken);
            Check.Equal(false, shown.Messages.Any(static one => one.Contains("damaged", StringComparison.Ordinal)));
        }

        foreach ((int seconds, bool slept) in new[] { (11, false), (60, true) })
        {
            using Place row = new();
            Screen shown = new();
            row.Add(Events.Started);
            row.Live();
            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            row.Clock.Go(seconds);
            await watch.PollAsync(cancellationToken);
            if (slept)
            {
                for (int elapsed = 0; elapsed < 10; elapsed += 2)
                {
                    Check.Equal(0, shown.Messages.Count);
                    row.Clock.Go(2);
                    await watch.PollAsync(cancellationToken);
                }
            }

            Check.Contains("No recent sign of progress", shown.Messages.Single());
        }

        foreach (string evidence in new[] { "old", "saved", "failed refresh", "different version", "different run", "unknown", "future", "stopped", "same", "upgrade" })
        {
            using Place row = new();
            DateTimeOffset started = row.Clock.GetUtcNow();
            row.Add(Events.Started);
            row.Clock.Go(2);
            DateTimeOffset opened = row.Clock.GetUtcNow();
            row.Live(runtime: "11.0.1");
            RuntimeCheck check = new(started, new(DotnetStatus.UpdateNeeded, "11.0.1", started, null, null, [], true, false, ""));
            AlarmWatch Watch() => new(row.Folder, "1", new Screen(), row.Clock)
            {
                CheckRuntime = _ => Task.FromResult<RuntimeCheck?>(check),
            };
            string Message() => row.Read(cancellationToken).Single(static one => one.Contains("The .NET inside", StringComparison.Ordinal));
            await using (AlarmWatch first = Watch())
            {
                await first.PollAsync(cancellationToken);
                await first.PollAsync(cancellationToken);
                Check.Contains("Open since", Message());
                Check.Contains("11.0.1, 2026-12-28 14:20:00 UTC (saved)", Message());
            }

            row.Clock.Go(5);
            DateTimeOffset now = row.Clock.GetUtcNow();
            string version = evidence == "upgrade" ? "11.0.2" : "11.0.1";
            row.Live(runtime: version, stopped: evidence == "stopped");
            check = new(evidence == "different run" ? started.AddSeconds(-1) : started,
                new(evidence == "unknown" ? DotnetStatus.Unknown : DotnetStatus.Safe,
                    evidence == "different version" ? "11.0.0" : version,
                    evidence == "old" ? opened : evidence == "future" ? now.AddMinutes(1) : now,
                    null, null, [], evidence is "saved" or "failed refresh", evidence == "failed refresh",
                    evidence == "failed refresh" ? "offline" : ""));
            await using AlarmWatch resumed = Watch();
            await resumed.PollAsync(cancellationToken);
            await resumed.PollAsync(cancellationToken);
            bool ended = evidence is "same" or "upgrade";
            Check.Contains(ended ? "Over since" : "Open since", Message());
            Check.Contains("11.0.1, 2026-12-28 14:20:00 UTC (saved)", Message());
            if (ended)
            {
                Check.Contains(version + ", 2026-12-28 14:20:07 UTC (fresh)", Message());
            }
        }

        using Place old = new();
        Screen told = new();
        bool? needed = null;
        int asked = 0;
        await using AlarmWatch dotnet = new(old.Folder, "1", told, old.Clock, _ => { asked++; return Task.FromResult(needed); });
        foreach ((bool? answer, int seconds, int messages, int questions) in new (bool?, int, int, int)[]
        {
            (null, 1, 0, 1), (true, 1, 0, 1), (true, 3600, 1, 2), (null, 3600, 1, 3), (false, 3600, 1, 4),
        })
        {
            needed = answer;
            old.Clock.Go(seconds);
            old.Live();
            await dotnet.PollAsync(cancellationToken);
            await dotnet.PollAsync(cancellationToken);
            Check.Equal((messages, questions), (told.Messages.Count(static one => one.Contains("The .NET inside", StringComparison.Ordinal)), asked), $"{answer} after {seconds} seconds");
        }
    }

    [Test]
    private static async Task A_quiet_log_needs_evidence_of_replies(CancellationToken cancellationToken)
    {
        const string quiet = "did not appear in the security log";
        foreach ((string name, int due, int logged, bool health, bool legacy, bool alarm) in new[]
        {
            ("departure only", 0, 0, false, false, false),
            ("reply and departure", 1, 1, false, false, false),
            ("older report and departure", 0, 0, false, true, false),
            ("older report missing a timed reply", 1, 0, false, true, true),
            ("missing visitor reply", 1, 0, false, false, true),
            ("public health reply", 1, 1, true, false, false),
            ("missing public health reply", 1, 0, true, false, true),
            ("delayed group", 12, 12, false, false, false),
            ("one missing from a group", 12, 11, false, false, true),
        })
        {
            using Place row = new();
            Screen shown = new();
            LiveFolder folder = new(row.Folder);
            LiveMeter meter = new([], new LiveTarget(100, 99), "one", row.Clock);
            row.Add(Events.Started);
            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            meter.Count("/slow", LiveResult.NotJudged, TimeSpan.Zero);
            row.Add(Events.VisitorLeft, 499);
            for (int i = 0; i < due; i++)
            {
                meter.Count("/reply", health ? LiveResult.NotJudged : LiveResult.Answered, TimeSpan.Zero, replyDue: true);
            }

            for (int second = 2; second <= 22; second += 2)
            {
                row.Clock.Go(2);
                if (logged > 0 && second == (due > 1 ? 10 : 2))
                {
                    row.Add(Events.Answered, 200, logged);
                }

                LiveState live = meter.Now(true, false);
                Check.Equal((long)due, live.Minute.Replies, name);
                LiveCount old = live.Minute with { Replies = null };
                Check.True(folder.Write(legacy ? live with { Minute = old, FiveMinutes = old, All = old } : live), folder.Problem);
                await watch.PollAsync(cancellationToken);
                Check.Equal(alarm && second >= 18 ? 1 : 0, shown.Messages.Count(static s => s.Contains(quiet, StringComparison.Ordinal)), name);
            }

            Check.Equal(alarm, row.Read(cancellationToken).Any(static s => s.Contains(quiet, StringComparison.Ordinal)), name);
        }

        foreach ((bool serving, bool alreadyServing, bool failed) in new[] { (false, false, false), (true, false, false), (true, true, false), (true, false, true) })
        {
            using Place place = new();
            Screen screen = new();
            await using AlarmWatch watch = place.Watch(screen);
            place.Add(Events.Started);
            place.Live(requests: alreadyServing ? 10 : 0);
            await watch.PollAsync(cancellationToken);
            place.Clock.Go(2);
            place.Live(requests: serving ? 10 : 0, failed: failed ? 10 : 0);
            await watch.PollAsync(cancellationToken);
            for (int elapsed = 0; elapsed < 16; elapsed += 2)
            {
                place.Clock.Go(2);
                place.Live(requests: serving ? 15 : 0, failed: failed ? 15 : 0);
                await watch.PollAsync(cancellationToken);
            }
            Check.Equal(serving ? 1 : 0, screen.Messages.Count);
            if (serving)
            {
                Check.Contains("did not appear", screen.Messages.Single());
                if (failed)
                {
                    place.Add(Events.ProgramFailed, 500, 14);
                }
                else
                {
                    place.Add(Events.Answered, 200);
                }

                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", place.Read(cancellationToken).Single(static one => one.Contains("did not appear", StringComparison.Ordinal)));
                Check.Contains("agniwatch alarms close answers", screen.Messages.Last(static one => one.Contains("did not appear", StringComparison.Ordinal)));
            }
        }

        foreach (EventKind kind in new[] { Events.SwitchReadOnlyRefused, Events.ProgramFailed })
        {
            using Place row = new();
            Screen shown = new();
            row.Add(Events.Started);
            row.Live();
            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            row.Add(kind, 503, 20);
            for (int elapsed = 0; elapsed < 20; elapsed += 2)
            {
                row.Clock.Go(2);
                row.Live(requests: 20, failed: 20);
                await watch.PollAsync(cancellationToken);
            }

            Check.Equal(false, shown.Messages.Any(static one => one.Contains("did not appear", StringComparison.Ordinal)));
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
            Check.Equal(0, screen.Messages.Count(static one => one.StartsWith("Over since", StringComparison.Ordinal)));
            for (int elapsed = 0; elapsed < 300; elapsed += 10)
            {
                place.Clock.Go(10);
                place.Live();
                await watch.PollAsync(cancellationToken);
            }

            Check.Equal(alarm ? 3 : 0, screen.Messages.Count(static one => one.StartsWith("Over since", StringComparison.Ordinal)));
        }

        foreach ((int key, EventKind first, EventKind second, string split, string only) in new[]
        {
            (Alarm.Addresses, Events.NoSuchAddress, Events.UnknownSiteName, "7 unknown addresses and 13 unknown site names", "0 unknown addresses and 300 unknown site names"),
            (Alarm.Unclear, Events.RequestNotClear, Events.WrongData, "7 unreadable requests and 13 submissions with invalid data", "0 unreadable requests and 300 submissions with invalid data"),
        })
        {
            using Place row = new();
            DateTimeOffset now = row.Clock.GetUtcNow();
            Alarm legacy = new(key, now, now, 20, 20, null, "") { Trigger = 20 };
            Check.Contains("Separate opening counts are unavailable", legacy.Text(TimeZoneInfo.Utc));
            row.Add(second, 400, 3);
            row.Clock.Go(1);
            row.Add(second, 400, 13);
            row.Clock.Go(299);
            row.Add(first, 400, 7);
            row.Live();
            string Message() => row.Read(cancellationToken).Single(line => line.Contains(split, StringComparison.Ordinal));
            await using (AlarmWatch watch = row.Watch(new()))
            {
                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", Message());
                Check.Contains("20 times", Message());
                row.Clock.Go(2);
                row.Add(first, 400, 4);
                row.Live();
                await watch.PollAsync(cancellationToken);
                Check.Contains("24 times", Message());
            }

            row.Clock.Go(301);
            await using (AlarmWatch watch = row.Watch(new()))
            {
                async Task ObserveAsync(int seconds, CancellationToken stop)
                {
                    row.Clock.Go(seconds);
                    row.Live();
                    await watch.PollAsync(stop);
                }

                row.Add(Events.Answered, 200);
                await ObserveAsync(0, cancellationToken);
                Check.Contains("Open since", Message());
                row.Clock.Go(300);
                row.Add(Events.Answered, 200);
                await ObserveAsync(0, cancellationToken);
                Check.Contains("Open since", Message());
                for (int elapsed = 0; elapsed < 290; elapsed += 10)
                {
                    await ObserveAsync(10, cancellationToken);
                }

                string away = row.Security + ".away";
                File.Move(row.Security, away);
                await ObserveAsync(10, cancellationToken);
                Check.Contains("Open since", Message());
                File.Move(away, row.Security);
                await ObserveAsync(2, cancellationToken);
                for (int elapsed = 0; elapsed < 290; elapsed += 10)
                {
                    await ObserveAsync(10, cancellationToken);
                }

                await ObserveAsync(9, cancellationToken);
                Check.Contains("Open since", Message());
                await ObserveAsync(1, cancellationToken);
                Check.Contains("Over since", Message());
                Check.Contains("stayed low for five minutes", Message());
                Check.DoesNotContain("problem cleared", Message());
            }

            using Place history = new();
            history.Add(second, 400, 300);
            history.Clock.Go(601);
            history.Live();
            await using AlarmWatch replay = history.Watch(new());
            await replay.PollAsync(cancellationToken);
            string past = history.Read(cancellationToken).Single();
            Check.Contains("while nobody was watching", past);
            Check.Contains(only, past);
        }

        foreach ((EventKind kind, int status, int comparable, int failed) in new[]
        {
            (Events.CopyEnded, 0, 40, 0), (Events.CopyEnded, 503, 50, 10),
            (Events.CopyEnded, 200, 40, 0), (Events.ProgramFailed, 0, 40, 0),
            (Events.ProgramFailed, 500, 50, 10), (Events.ProgramFailed, 600, 40, 0),
            (Events.Answered, 101, 40, 0), (Events.Answered, 200, 50, 0),
            (Events.Answered, 503, 50, 10), (Events.NotAllowed, 403, 40, 0),
            (Events.VisitorLeft, 499, 40, 0), (Events.LogNotWritten, 503, 40, 0),
        })
        {
            using Place row = new();
            row.Add(Events.Answered, 200, 50);
            row.Version = "two";
            row.Clock.Go(1);
            row.Add(Events.Started);
            row.Add(Events.Answered, 200, 40);
            row.Add(kind, status, 10);
            await using AlarmWatch watch = row.Watch(new());
            await watch.PollAsync(cancellationToken);
            Check.Equal(failed == 10, row.Read(cancellationToken).Any(static line => line.Contains("new version", StringComparison.Ordinal)), kind.Meaning);
            var reader = new AgniWatch.Reader.LogReader(row.Folder, "test", row.Clock, true);
            var report = await reader.CompareAsync("one", "two", cancellationToken);
            string Value(string name) => report.Parts[0].Rows.Single(cells => cells[0].Text == name)[2].Text;
            Check.Equal(comparable.ToString(System.Globalization.CultureInfo.InvariantCulture), Value("comparable requests"));
            Check.Equal(failed.ToString(System.Globalization.CultureInfo.InvariantCulture), Value("failed comparable requests"));
            Check.Equal(comparable < 50, report.Notes.Any(static text => text.Contains("too few comparable", StringComparison.Ordinal)));
            if (kind == Events.CopyEnded)
            {
                Check.Equal(failed == 0 ? "10" : "0", Value("other copy endings"));
            }
        }

        foreach ((string later, int needed) in new[] { ("two", 200), ("three", 50) })
        {
            using Place row = new();
            row.Add(Events.Answered, 200, 50);
            row.Version = "two";
            row.Clock.Go(1);
            row.Add(Events.Answered, 200, 40);
            row.Add(Events.ProgramFailed, 500, 10);
            string Warning() => row.Read(cancellationToken).Single(static line => line.Contains("new version", StringComparison.Ordinal));
            await using (AlarmWatch watch = row.Watch(new()))
            {
                await watch.PollAsync(cancellationToken);
                Check.Contains("Open since", Warning());
            }

            row.Version = later;
            row.Add(Events.Answered, 200, needed);
            row.Clock.Go(1);
            row.Add(Events.CopyEnded, times: 12);
            row.Add(Events.Answered, 200, needed - 1);
            await using AlarmWatch resumed = row.Watch(new());
            await resumed.PollAsync(cancellationToken);
            Check.Contains("Open since", Warning());
            await resumed.PollAsync(cancellationToken);
            Check.Contains("Open since", Warning());
            row.Clock.Go(2);
            row.Add(Events.Answered, 200);
            await resumed.PollAsync(cancellationToken);
            Check.Contains("Over since", Warning());
            Check.Contains(later == "two" ? "last 200 comparable requests" : "A different version", Warning());
            Check.DoesNotContain("problem cleared", Warning());
        }

        foreach ((int sample, int before, int after, bool alarm) in new[]
        {
            (20, 0, 15, false), (100, 0, 9, false), (100, 10, 20, false), (100, 1, 20, true),
            (49, 0, 10, false), (50, 0, 10, true), (200, 5, 15, true), (201, 0, 10, false),
            (200, 5, 14, false), (120, 4, 12, true), (120, 4, 11, false),
        })
        {
            using Place place = new();
            Screen screen = new();
            foreach ((string version, int failures) in new[] { ("one", before), ("two", after) })
            {
                place.Version = version;
                place.Add(Events.Started);
                if (failures > 0)
                {
                    place.Add(Events.ProgramFailed, 500, failures);
                }

                place.Add(Events.Answered, 200, sample - failures);
                place.Clock.Go(1);
            }

            place.Live();
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            Check.Equal(alarm, screen.Messages.Any(static one => one.Contains("new version", StringComparison.Ordinal)));
        }

        foreach ((EventKind kind, bool lateStart, bool offline) in new[]
        {
            (Events.NotSignedIn, false, false), (Events.NotSignedIn, true, false), (Events.NotSignedIn, false, true),
            (Events.LimitReached, false, false), (Events.NotAllowed, false, false),
            (Events.OtherWebsite, false, false), (Events.CopyEnded, false, false),
        })
        {
            using Place row = new();
            Screen shown = new();
            if (offline)
            {
                await using AlarmWatch before = row.Watch(shown);
                await before.PollAsync(cancellationToken);
                row.Clock.Go(2);
            }

            for (int elapsed = 0; elapsed < (lateStart ? 1200 : 0); elapsed += 10)
            {
                row.Add(kind, 400, 200);
                row.Clock.Go(10);
            }

            if (offline)
            {
                row.Add(kind, 400, 300);
                row.Clock.Go(601);
            }

            await using (AlarmWatch watch = row.Watch(shown))
            {
                for (int elapsed = 0; elapsed < (offline ? 0 : 2400); elapsed += 10)
                {
                    row.Add(kind, 400, 200);
                    row.Live();
                    await watch.PollAsync(cancellationToken);
                    Check.Equal(false, shown.Messages.Any(static one => one.StartsWith("Over since", StringComparison.Ordinal)), kind.Meaning);
                    row.Clock.Go(10);
                }

                if (offline)
                {
                    row.Live();
                    await watch.PollAsync(cancellationToken);
                    Check.Contains("while nobody was watching, from", shown.Messages.Single());
                }
                else
                {
                    Check.Equal(1, row.Read(cancellationToken).Count, kind.Meaning);
                    row.Clock.Go(300);
                    row.Live();
                    await watch.PollAsync(cancellationToken);
                    Check.Contains("Open since", row.Read(cancellationToken).Single());
                }
            }

            shown.Messages.Clear();
            await using AlarmWatch after = row.Watch(shown);
            row.Clock.Go(offline ? 0 : 301);
            row.Live();
            await after.PollAsync(cancellationToken);
            if (offline)
            {
                Check.Equal(0, shown.Messages.Count);
            }
            else
            {
                Check.Contains("Open since", row.Read(cancellationToken).Single());
                row.Clock.Go(301);
                row.Live();
                await after.PollAsync(cancellationToken);
                Check.Contains("Over since", row.Read(cancellationToken).Single());
            }
        }

        foreach (EventKind kind in new[]
        {
            Events.SwitchReadOnlyRefused, Events.SwitchPersonRefused, Events.SwitchNetworkRefused,
            Events.SwitchKeysRefused, Events.LimitReached, Events.LogNotWritten, Events.CopyEnded, Events.ProgramFailed,
        })
        {
            using Place row = new();
            Screen shown = new();
            await using AlarmWatch watch = row.Watch(shown);
            row.Add(Events.Started);
            row.Add(Events.Answered, 200, 50);
            row.Version = "brief";
            row.Add(Events.Started);
            row.Add(Events.Answered, 200);
            row.Version = "broken";
            row.Add(Events.Started);
            row.Add(kind, 503, 10);
            bool failure = kind == Events.CopyEnded || kind == Events.ProgramFailed;
            row.Add(Events.Answered, 200, failure ? 40 : 50);
            await watch.PollAsync(cancellationToken);
            Check.Equal(failure, shown.Messages.Any(static one => one.Contains("new version", StringComparison.Ordinal)), kind.Meaning);
            if (!failure)
            {
                continue;
            }

            row.Clock.Go(1);
            row.Version = "next";
            row.Add(Events.Started);
            row.Add(Events.Answered, 200, 49);
            await watch.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).Single(static one => one.Contains("new version", StringComparison.Ordinal)));
            row.Add(Events.Answered, 200);
            await watch.PollAsync(cancellationToken);
            Check.Contains("Over since", row.Read(cancellationToken).Single(static one => one.Contains("new version", StringComparison.Ordinal)));

            row.Version = "another";
            row.Add(Events.Started);
            row.Add(kind, 503, 10);
            row.Add(Events.Answered, 200, 189);
            await watch.PollAsync(cancellationToken);
            Check.Contains("Open since", row.Read(cancellationToken).First(static one => one.Contains("new version", StringComparison.Ordinal)));
            row.Clock.Go(1);
            row.Add(Events.Answered, 200, 200);
            await watch.PollAsync(cancellationToken);
            Check.Equal(false, row.Read(cancellationToken).Any(static one => one.StartsWith("Open since", StringComparison.Ordinal) && one.Contains("new version", StringComparison.Ordinal)));
        }
    }

    [Test]
    private static async Task A_bad_log_cannot_speak_for_the_website(CancellationToken cancellationToken)
    {
        foreach (string trouble in new[] { "changed line", "changed interior", "broken link", "missing old part", "link to file", "open to others", "cut off", "missing active" })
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
                case "cut off":
                    File.AppendAllText(place.Security, "{");
                    await watch.PollAsync(cancellationToken);
                    Check.Equal(false, screen.Messages.Any(static one => one.Contains("damaged", StringComparison.Ordinal)));
                    break;
                case "missing active":
                    await watch.PollAsync(cancellationToken);
                    File.Delete(place.Security);
                    await watch.PollAsync(cancellationToken);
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
            if (trouble == "missing old part")
            {
                Check.Contains("If you moved them yourself, this is fine", screen.Messages.Single());
                await watch.PollAsync(cancellationToken);
                Check.Equal(1, screen.Messages.Count);
                File.WriteAllText(place.Security, OpenLog.Text(place.Security).Replace("WEB-0904", "WEB-0900", StringComparison.Ordinal));
                await watch.PollAsync(cancellationToken);
            }

            string damage = screen.Messages.Single(static one => one.Contains("damaged or cannot be read", StringComparison.Ordinal));
            Check.Contains(trouble switch
            {
                "open to others" => "may open this file",
                "link to file" => "must not be links",
                "cut off" => "last line was cut off",
                "missing active" => "security.log is missing",
                "broken link" => "does not continue",
                _ => "was changed",
            }, damage);
        }

        using (Place row = new())
        {
            Screen shown = new();
            row.Add(Events.CopyRefused);
            File.WriteAllText(row.Security, OpenLog.Text(row.Security).TrimEnd('\n'));
            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            Check.Equal(0, shown.Messages.Count);
            File.AppendAllText(row.Security, "\n");
            await watch.PollAsync(cancellationToken);
            Check.Contains("private connection", shown.Messages.Single());
        }

        foreach ((int ahead, long count) in new[] { (11, 1L), (0, 1_000_000_000_001L) })
        {
            using Place row = new();
            string folder = Path.GetDirectoryName(row.AlarmFile) ?? throw new InvalidOperationException();
            LogFile.MakeFolder(folder);
            DateTimeOffset at = row.Clock.GetUtcNow().AddSeconds(ahead);
            using (FileStream file = LogFile.CreatePrivate(row.AlarmFile, new() { Mode = FileMode.CreateNew, Access = FileAccess.Write }))
            {
                row.AddTo(file, Events.AlarmOpened, 0, null,
                    FormattableString.Invariant($"800 {at.UtcTicks} {at.UtcTicks} {count} 1 0  | planted"));
            }

            row.ResetChain();
            row.Add(Events.CopyRefused);
            Screen shown = new();
            await using AlarmWatch watch = row.Watch(shown);
            await watch.PollAsync(cancellationToken);
            bool future = ahead > 0;
            Check.Equal(!future, shown.Messages.Any(static one => one.Contains("alarm file was damaged", StringComparison.Ordinal)));
            Check.Contains("1 time", (future ? shown.Startup : shown.Messages).Single(static one => one.Contains("private connection", StringComparison.Ordinal)));
        }

        foreach ((string name, Action<Place> before, Action<Place> after, string[] told, string[] silent) in new (string, Action<Place>, Action<Place>, string[], string[])[]
        {
            ("the damaged file is replaced", static one => one.Add(Events.Started), static one =>
            {
                File.Move(one.Security, one.Security + ".away");
                one.ResetChain();
                one.Add(Events.Started);
                one.Add(Events.TrapUsed);
                one.Add(Events.NotSignedIn, times: 1000);
            }, ["trap key", "missing or wrong keys"], []),
            ("an older file is damaged", static one =>
            {
                one.Add(Events.Started);
                one.Add(Events.Stopped);
                string link = one.Rotate();
                one.Add(Events.LogContinues, detail: link);
                string older = Directory.GetFiles(one.Folder, "security-*.log").Single();
                File.WriteAllText(older, File.ReadAllText(older).Replace("planted", "Planted", StringComparison.Ordinal));
            }, static one =>
            {
                one.Add(Events.TrapUsed);
                one.Add(Events.NotSignedIn, times: 1000);
            }, ["is damaged", "trap key", "missing or wrong keys"], []),
            ("a clock that ran ahead once", static one =>
            {
                one.Clock.Go(86_400);
                one.Add(Events.Answered, 200);
                one.Clock.Go(-86_400);
                one.Add(Events.Answered, 200);
            }, static one => one.Add(Events.NotSignedIn, times: 1000), ["missing or wrong keys"], []),
            ("the space is still short after a start", static one => { }, static one => { one.Add(Events.LogNearlyFull); one.Add(Events.Started); }, ["nearly used up"], ["cleared"]),
            ("lost events were told", static one => { one.Add(Events.Started); one.Live(failed: 0); }, static one => { one.Live(failed: 10); one.Clock.Go(4); one.Add(Events.LogResumed, times: 10); }, ["10 events were lost"], ["did not appear"]),
        })
        {
            using Place place = new();
            Screen screen = new();
            before(place);
            await using AlarmWatch watch = place.Watch(screen);
            await watch.PollAsync(cancellationToken);
            after(place);
            for (int look = 0; look < 45; look++)
            {
                await watch.PollAsync(cancellationToken);
                place.Clock.Go(2);
            }

            string all = string.Join('\n', screen.Messages);
            Check.True(told.All(one => all.Contains(one, StringComparison.Ordinal)), $"{name}: {all}");
            Check.True(!silent.Any(one => all.Contains(one, StringComparison.Ordinal)), $"{name}: {all}");
        }
    }

    [Test]
    private static async Task Each_way_reports_failure_of_the_other(CancellationToken cancellationToken)
    {
        foreach (string replacement in new[] { "empty", "unrelated", "restored" })
        {
            using Place row = new();
            row.Add(Events.TrapUsed);
            row.Live();
            await using (AlarmWatch first = row.Watch(new()))
            {
                await first.PollAsync(cancellationToken);
            }

            string saved = row.AlarmFile + ".saved";
            File.Move(row.AlarmFile, saved);
            using (FileStream file = LogFile.CreatePrivate(row.AlarmFile, new() { Mode = FileMode.CreateNew, Access = FileAccess.Write }))
            {
                await file.WriteAsync("{}\n"u8.ToArray(), cancellationToken);
            }

            Screen shown = new();
            await using (AlarmWatch check = row.Watch(shown))
            {
                row.Clock.Go(2);
                row.Live();
                await check.PollAsync(cancellationToken);
                Check.Contains("alarm file was damaged", shown.Messages.Single(static line => line.Contains("alarm file was damaged", StringComparison.Ordinal)));
                File.Move(row.AlarmFile, row.AlarmFile + ".damaged");
                if (replacement == "restored")
                {
                    File.Move(saved, row.AlarmFile);
                }
                else if (replacement == "unrelated")
                {
                    using Place other = new();
                    other.Add(Events.ProgramFailed, 500);
                    await using (AlarmWatch writer = other.Watch(new()))
                    {
                        await writer.PollAsync(cancellationToken);
                    }

                    File.Copy(other.AlarmFile, row.AlarmFile);
                }

                row.Clock.Go(2);
                row.Add(Events.CopyRefused);
                row.Live();
                await check.PollAsync(cancellationToken);
                bool restored = replacement == "restored";
                var reading = AlarmWatch.Read(row.Folder, row.Clock, true, cancellationToken);
                Check.Equal(!restored, reading.Damaged, replacement);
                Check.True(reading.Alarms.Any(static line => line.Contains("private connection", StringComparison.Ordinal)), "new decisions were saved");
                string expected = restored ? "Earlier records are readable again" : "Earlier alarm history is incomplete";
                Check.True(shown.Messages.Any(line => line.Contains(expected, StringComparison.Ordinal)), replacement + " " + string.Join(" / ", shown.Messages));
                Check.Equal(restored, shown.Messages.Any(static line => line.StartsWith("Over since", StringComparison.Ordinal)), replacement);
            }

            row.Clock.Go(2);
            row.Live();
            await using AlarmWatch resumed = row.Watch(new());
            await resumed.PollAsync(cancellationToken);
            var final = AlarmWatch.Read(row.Folder, row.Clock, true, cancellationToken);
            Check.Equal(replacement != "restored", final.Damaged, replacement);
            Check.Equal(replacement != "restored", final.Alarms.Any(static line => line.Contains("Earlier alarm history is incomplete", StringComparison.Ordinal)), replacement);
        }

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
            if (screenFails)
            {
                Check.True(screen.Startup.Any(static one => one.Contains("private connection", StringComparison.Ordinal)), "the open alarm was shown again");
            }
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

        foreach (bool rotate in new[] { false, true })
        {
            using Place row = new();
            row.Add(Events.CopyRefused);
            await using AlarmWatch watch = row.Watch(new());
            await watch.PollAsync(cancellationToken);
            Check.Contains("1 time.", row.Read(cancellationToken).Single());
            if (rotate)
            {
                string link = row.Rotate();
                row.Add(Events.LogContinues, detail: link);
            }

            row.Clock.Go(-9);
            row.Add(Events.CopyRefused, times: 3);
            row.Clock.Go(70);
            await watch.PollAsync(cancellationToken);
            Check.Equal(true, row.Read(cancellationToken).Single().Contains("4 times.", StringComparison.Ordinal),
                $"rotate={rotate}: {string.Join(' ', row.Read(cancellationToken))}");
            await watch.PollAsync(cancellationToken);
            Check.Equal(true, row.Read(cancellationToken).Single().Contains("4 times.", StringComparison.Ordinal),
                $"rotate={rotate}: {string.Join(' ', row.Read(cancellationToken))}");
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

        foreach (bool hasAlarm in new[] { true, false })
        {
            using Place row = new();
            if (hasAlarm)
            {
                row.Add(Events.CopyRefused);
            }

            await using (AlarmWatch seed = row.Watch(new()))
            {
                await seed.PollAsync(cancellationToken);
            }

            Screen shown = new();
            await using AlarmWatch owner = row.Watch(shown);
            using CancellationTokenSource stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task running = owner.RunAsync(stopped.Token);
            try
            {
                await shown.Ready.Task.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
                using StringWriter competing = new();
                int result = await AgniWatch.Tool.Program.RunAsync(["watch", "--log", row.Folder], competing, competing, row.Clock, cancellationToken)
                    .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
                Check.Equal(true, result != 0);
                Check.Contains("another agniwatch watch already runs", competing.ToString());
                Check.Contains(hasAlarm ? "private connection" : "No alarms are open", string.Join('\n', shown.Startup));
            }
            finally
            {
                await stopped.CancelAsync();
                try
                {
                    await running;
                }
                catch (OperationCanceledException) when (stopped.IsCancellationRequested)
                {
                }
            }
        }

        string typo = place.Folder + "-typo";
        using (StringWriter text = new())
        {
            Check.Equal(2, await AgniWatch.Tool.Program.RunAsync(["watch", "--log", typo], text, text, place.Clock, cancellationToken));
            Check.Contains("there is no security log in", text.ToString());
            Check.Equal(false, Directory.Exists(typo));
        }

        await CloseByHandAsync(cancellationToken);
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

    private static async Task CloseByHandAsync(CancellationToken cancellationToken)
    {
        string[] log = ["alarms", "close", "log", "--why", "a disk was replaced"], answers = ["alarms", "close", "answers", "--why", "we tested it"];
        await using Scene scene = new(cancellationToken);
        scene.Place.Add(Events.Started);
        await scene.LookAsync(8);
        async Task ExpectAsync(string[] words, int expected, string told)
        {
            (int code, string text) = await scene.CommandAsync(words);
            Check.Equal(expected, code, string.Join(' ', words) + ": " + text);
            Check.Contains(told, text);
        }

        foreach ((string[] words, int code, string told) in new (string[], int, string)[]
        {
            (["alarms", "close"], 2, "agniwatch alarms close log"), (["alarms", "close", "keys", "--why", "test"], 2, "No other alarm can be closed by hand"),
            (["alarms", "close", "log"], 2, "Give a reason"), (["alarms", "close", "log", "--why", new string('x', 201)], 2, "up to 200"),
            (["alarms", "close", "log", "--why", "why?"], 2, "question mark"), (["check", "--why", "test"], 2, "belongs only to"),
            (log, 1, "No such alarm is open"),
        })
        {
            await ExpectAsync(words, code, told);
        }

        byte[] whole = File.ReadAllBytes(scene.Place.Security);
        foreach (bool watched in new[] { true, false })
        {
            File.AppendAllText(scene.Place.Security, "{");
            await scene.LookAsync(4);
            await ExpectAsync(log, 1, "the last line was cut off");
            if (!watched)
            {
                await scene.StopAsync();
                await ExpectAsync(log, 1, "the last line was cut off");
            }

            File.WriteAllBytes(scene.Place.Security, whole);
            (int Code, string Text)[] both = await scene.CommandsAsync(log, log);
            Check.Equal(1, both.Count(static one => one.Code == 0), string.Join(" / ", both));
            Check.Equal(1, both.Count(static one => one.Code == 1), string.Join(" / ", both));
            Check.Contains("Reason: a disk was replaced", scene.Place.Read(cancellationToken)[0]);
            Check.Contains("by " + LogText.Clean(Environment.UserName), scene.Place.Read(cancellationToken)[0]);
            await scene.RestartAsync();
            await scene.LookAsync(4);
            Check.Equal(false, scene.Place.Read(cancellationToken).Any(static one => one.StartsWith("Open since", StringComparison.Ordinal)));
        }

        foreach (bool watched in new[] { true, false })
        {
            await using Scene row = new(cancellationToken);
            string active = row.Place.Security;
            row.Place.Add(Events.Started);
            await row.LookAsync(3);
            await row.BreakAsync(active, static path => File.AppendAllText(path, "{"));
            await row.LookAsync(3);
            if (!watched)
            {
                await row.StopAsync();
            }

            async Task RefusedAsync(string reason, CancellationToken stop)
            {
                (int code, string text) = await row.CommandAsync(log);
                Check.Equal(1, code, text);
                Check.Contains(reason, text);
                Check.Contains("Open since", row.Place.Read(stop).Single(static s => s.Contains("security log is damaged", StringComparison.Ordinal)));
                Check.Equal(false, row.Screen.Messages.Any(static s => s.StartsWith("Closed at", StringComparison.Ordinal)));
            }

            string aside = active + ".aside";
            File.Move(active, aside);
            await RefusedAsync("security.log is missing", cancellationToken);
            await using (FileStream empty = row.Place.Open())
            {
            }

            await row.LookAsync(3);
            await RefusedAsync("log is empty", cancellationToken);
            File.Move(aside, active, overwrite: true);
            await row.LookAsync(3);

            string link = row.Place.Rotate();
            string archive = Directory.GetFiles(row.Place.Folder, "security-*.log").Single();
            row.Place.Add(Events.LogContinues, detail: link);
            File.Move(archive, aside);
            await row.LookAsync(3);
            await RefusedAsync("deletion is not recorded", cancellationToken);
            if (watched)
            {
                File.Move(aside, archive);
            }
            else
            {
                string name = Path.GetFileName(archive);
                row.Place.Add(Events.LogDeleted, detail: $"1 file(s), from {name} to {name}");
            }

            await row.LookAsync(3);
            Check.Contains("Open since", row.Place.Read(cancellationToken).Single(static s => s.Contains("security log is damaged", StringComparison.Ordinal)));
            (int done, string message) = await row.CommandAsync(log);
            Check.Equal(0, done, message);
            await row.RestartAsync();
            await row.LookAsync(3);
            string closed = row.Place.Read(cancellationToken).Single(static s => s.Contains("security log is damaged", StringComparison.Ordinal));
            Check.Contains("Closed at", closed);
            Check.Contains("by " + LogText.Clean(Environment.UserName), closed);
            Check.Contains("Reason: a disk was replaced", closed);
        }

        await scene.SilentAsync(14);
        await ExpectAsync(answers, 1, "still does not show them");
        scene.Place.Add(Events.Answered, 200);
        await scene.StopAsync();
        await ExpectAsync(answers, 1, "still does not show them");
        foreach (bool running in new[] { false, true })
        {
            if (running)
            {
                await scene.RestartAsync();
            }

            scene.Broken = true;
            File.Delete(scene.Place.LiveFile);
            await ExpectAsync(answers, 1, "cannot be checked");
        }

        scene.Broken = false;
        await scene.LookAsync(40);
        await ExpectAsync(answers, 0, "Reason: we tested it");
        await scene.SilentAsync(14);
        Check.Contains("Open since", scene.Place.Read(cancellationToken)[0]);
        Check.Equal(0, Directory.GetFiles(Path.Combine(scene.Place.Folder, AlarmBook.Folder), "*.re*").Length, "no request or reply is left behind");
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

    internal sealed class Screen : IAlarmWay
    {
        public bool Fails { get; set; }
        public List<string> Messages { get; } = [];
        public List<string> Startup { get; } = [];
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<bool> TellAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Fails)
            {
                if (message.StartsWith("Still open.", StringComparison.Ordinal) || message == "No alarms are open.")
                {
                    Startup.Add(message);
                    Ready.TrySetResult();
                }
                else
                {
                    Messages.Add(message);
                }
            }

            return ValueTask.FromResult(!Fails);
        }
    }

    internal sealed class Place : IDisposable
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

        public FileStream Open()
        {
            FileStream file = LogFile.CreatePrivate(Security, new()
            {
                Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 65536,
            });
            file.Seek(0, SeekOrigin.End);
            return file;
        }

        public void Add(EventKind kind, int status = 0, long? times = 1, string detail = Personal)
        {
            using FileStream file = Open();
            AddTo(file, kind, status, times, detail);
        }

        public void AddTo(FileStream file, EventKind kind, int status, long? times, string detail = Personal)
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

        public void ResetChain()
        {
            chain = new byte[32];
            number = 0;
        }

        public void Live(bool stopped = false, bool healthy = true, long requests = 0, long failed = 0, bool? logRoom = null, string? runtime = null)
        {
            LiveCount count = LiveCount.None with { Requests = requests, Judged = Math.Max(0, requests - failed), Failed = failed };
            Check.True(new LiveFolder(Folder).Write(new LiveState(Clock.GetUtcNow(), started, Version, stopped, healthy,
                new LiveTarget(100, 99), count, count, count, [], [new LiveStep(LiveStep.OwnVisit, healthy ? 2 : 1, 1, 1, 1)], [], Dotnet: runtime, LogRoom: logRoom)), "the live file was written");
        }
    }

    internal sealed class Clock : TimeProvider
    {
        private long seconds;
        private long shift;
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 28, 14, 20, 0, TimeSpan.Zero).AddSeconds(seconds + shift);
        public override long GetTimestamp() => seconds;
        public override long TimestampFrequency => 1;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public void Go(long amount) => seconds += amount;
        public void Set(long amount) => shift += amount;
    }
}
