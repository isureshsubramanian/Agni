using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AgniWatch;
using AgniWeb.Front;
using Agni.TestRunner;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgniWeb.Tests.Limits;

internal static class ConnectionTests
{
    [Test]
    private static async Task Exactly_the_limit_of_connections_and_data_works(CancellationToken cancellationToken)
    {
        (string Name, Settings Settings, string Text, int Most, string Detail)[] rows =
        [
            ("all", new() { Copies = 1, Connections = 3 }, LimitSite.Text("GET", "/hello", 0), 3, "connections closed: connections 1"),
            ("one network", new() { Copies = 1, ConnectionsPerNetwork = 6 }, LimitSite.Text("GET", "/hello", 0), 6, "connections closed: connections for each network 1"),
            ("unfinished", new() { Copies = 1, ConnectionsPerNetwork = 12 }, "GET /hel", 3, "connections closed: unfinished connections for each network 1"),
        ];
        foreach ((string name, Settings settings, string text, int most, string detail) in rows)
        {
            await using LimitSite site = await LimitSite.OpenAsync(settings, cancellationToken);
            List<Socket> visitors = [];
            for (int i = 0; i < most; i++)
            {
                visitors.Add(await LimitSite.ComeAsync(site.Port, text, cancellationToken));
                Check.True(text.EndsWith('\n') ? (await LimitSite.ReadAsync(visitors[i], cancellationToken)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal) : !await LimitSite.IsClosedAsync(visitors[i], cancellationToken), $"{name}: visitor {i + 1}");
            }

            Check.Equal(0, await site.AskAsync("GET", "/hello", null, null, cancellationToken), name);
            await LimitSite.UntilAsync(() => site.Log.Details(Events.LimitReached).Contains(detail), 5, $"{name}: {string.Join(" | ", site.Log.Details(Events.LimitReached))}", cancellationToken);
            visitors.ForEach(static visitor => visitor.Dispose());
            await LimitSite.UntilAsync(() => site.Limits.OpenConnections == 0, 5, $"{name}: all must be free again", cancellationToken);
            Check.Equal(200, await site.AskAsync("GET", "/hello", null, null, cancellationToken), name);
        }

        await using LimitSite data = await LimitSite.OpenAsync(new() { Copies = 1, BodyBytes = 1000 }, cancellationToken);
        Check.Equal(200, await data.AskAsync("POST", "/echo", null, Title(1000), cancellationToken));
        Check.Equal(413, await data.AskAsync("POST", "/echo", null, Title(1001), cancellationToken));
        Connections networks = new(4);
        Check.True(networks.Take(Visitor.Of(IPAddress.Parse("2001:db8::1")), out _) is not null, "the first connection");
        Check.True(networks.Take(Visitor.Of(IPAddress.Parse("2001:db8::2")), out _) is null, "the same /64");
        Check.True(networks.Take(Visitor.Of(IPAddress.Parse("2001:db8:0:1::1")), out _) is not null, "another /64");
        KestrelServerOptions options = new();
        data.Limits.SetUp(options);
        Check.Equal((0L, 1000L), (options.Limits.MaxConcurrentUpgradedConnections, options.Limits.MaxRequestBodySize));
    }

    [Test]
    private static async Task Slow_and_deaf_visitors_are_sent_away_in_time(CancellationToken cancellationToken)
    {
        Settings settings = new() { Copies = 4, HeaderSeconds = 2, IdleSeconds = 4, RequestSeconds = 12, BodyBytes = 4_000_000, AnswerBytes = 4_000_000 };
        string hello = LimitSite.Text("GET", "/hello", 0);
        string big = LimitSite.Text("POST", "/echo", 3_000_000) + Title(3_000_000);
        string last = string.Concat(Enumerable.Repeat(LimitSite.Text("POST", "/echo", 20_000) + Title(20_000), 24)) + hello.Replace("\r\n\r\n", "\r\nConnection: close\r\n\r\n", StringComparison.Ordinal);
        (string Name, string Text, bool Letters, double Least, double Most, string Detail, Settings Settings)[] rows =
        [
            ("letters in the headers", "GET /hello HTTP/1.1\r\nHost: localhost\r\nX: ", true, 1, 5, "header time", settings),
            ("letters in the data", LimitSite.Text("POST", "/echo", 5000), true, 5, 9, "speed of sent data", settings),
            ("nothing sent", "", false, 3, 7, "no request sent", settings),
            ("a small answer not read", hello, false, 3, 7, "", settings),
            ("a big answer not read", big, false, 3, 9, OperatingSystem.IsWindows() ? "" : "answer not taken", settings),
            ("a big answer below the lowest speed", big, false, 5, OperatingSystem.IsWindows() ? 20 : 10, OperatingSystem.IsWindows() ? "" : "speed of taken data", settings with { IdleSeconds = 15, SlowestBytesPerSecond = 3_000_000 }),
            ("the last answers not read", last, false, OperatingSystem.IsLinux() ? 0 : 3, 9, OperatingSystem.IsMacOS() ? "answer not taken" : "", settings),
        ];
        await Task.WhenAll(rows.Select(async row =>
        {
            await using LimitSite site = await LimitSite.OpenAsync(row.Settings, cancellationToken);
            Check.Equal(200, await site.AskAsync("GET", "/hello", null, null, cancellationToken));
            await LimitSite.UntilAsync(() => site.Limits.OpenConnections == 0, 5, "the first visitor left", cancellationToken);
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using Socket visitor = await LimitSite.ComeAsync(site.Port, row.Text, cancellationToken);
            await LimitSite.UntilAsync(() => site.Limits.OpenConnections == 1, 2, "the visitor came", cancellationToken);
            Task letters = row.Letters ? SendLettersAsync(visitor, stop.Token) : Task.CompletedTask;
            double held = await LimitSite.UntilAsync(() => site.Limits.OpenConnections == 0, row.Most, $"{row.Name}: held longer than {row.Most} seconds", cancellationToken);
            Check.True(held >= row.Least, $"{row.Name}: ended after {held} seconds already");
            await stop.CancelAsync();
            await letters;
            Check.Equal(0, site.Limits.PlacesTaken, row.Name);
            Check.Equal(200, await site.AskAsync("GET", "/hello", null, null, cancellationToken), row.Name);
            site.Limits.Dispose();
            Check.True(row.Detail.Length == 0 || site.Log.Details(Events.LimitReached).Any(detail => detail.Contains(row.Detail, StringComparison.Ordinal)), $"{row.Name}: {string.Join(" | ", site.Log.Details(Events.LimitReached))}");
        }));
    }

    [Test]
    private static async Task One_person_cannot_take_everything(CancellationToken cancellationToken)
    {
        {
            var provider = new HandClock();
            var window = System.TimeSpan.FromSeconds(10);
            var sliding = new MessageLimit(2, window, provider);

            foreach (var (elapsed, expected) in new (System.TimeSpan Elapsed, bool Expected)[]
            {
                (System.TimeSpan.Zero, true),
                (System.TimeSpan.FromSeconds(4), true),
                (System.TimeSpan.FromSeconds(10) - System.TimeSpan.FromTicks(1), false),
                (System.TimeSpan.FromSeconds(10), true),
                (System.TimeSpan.FromSeconds(3), false),
                (System.TimeSpan.FromSeconds(14) - System.TimeSpan.FromTicks(1), false),
                (System.TimeSpan.FromSeconds(14), true),
                (System.TimeSpan.FromSeconds(14), false),
            })
            {
                provider.Go((elapsed.Ticks - provider.GetTimestamp()) / (double)TimeSpan.TicksPerSecond);
                Check.Equal(expected, sliding.TryAcquire());
            }

            foreach (var (maximum, invalidWindow) in new (int Maximum, System.TimeSpan Window)[]
            {
                (0, window),
                (-1, window),
                (1, System.TimeSpan.Zero),
                (1, System.TimeSpan.FromTicks(-1)),
            })
            {
                var rejected = false;
                try
                {
                    _ = new MessageLimit(maximum, invalidWindow, provider);
                }
                catch (System.ArgumentOutOfRangeException)
                {
                    rejected = true;
                }

                Check.True(rejected, $"Expected rejection for maximum {maximum} and window {invalidWindow}.");
            }

            foreach (var (maximum, attempts, expected) in new (int Maximum, int Attempts, int Expected)[]
            {
                (1, 32, 1),
                (5, 64, 5),
                (64, 16, 16),
            })
            {
                var concurrent = new MessageLimit(maximum, window, provider);
                var tasks = new System.Threading.Tasks.Task<bool>[attempts];
                for (var index = 0; index < tasks.Length; index++)
                {
                    tasks[index] = System.Threading.Tasks.Task.Run(() => concurrent.TryAcquire(), cancellationToken);
                }

                var accepted = 0;
                foreach (var result in await System.Threading.Tasks.Task.WhenAll(tasks))
                {
                    accepted += result ? 1 : 0;
                }

                Check.Equal(expected, accepted);
            }
        }

        await using LimitSite site = await LimitSite.OpenAsync(new() { Copies = 4 }, cancellationToken);
        int[] warm = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => site.AskAsync("GET", "/slow", "ann", null, cancellationToken)));
        Check.SameItems([200, 200, 200], warm);
        Task<int>[] many = [.. Enumerable.Range(0, 30).Select(_ => site.AskAsync("GET", "/slow", "ann", null, cancellationToken))];
        await LimitSite.UntilAsync(() => site.Limits.PlacesTaken == 3, 5, "ann must hold three places", cancellationToken);
        long begin = TimeProvider.System.GetTimestamp();
        Check.Equal(200, await site.AskAsync("GET", "/hello", "ben", null, cancellationToken));
        double waited = TimeProvider.System.GetElapsedTime(begin).TotalSeconds;
        Check.True(waited < 0.5, $"ben waited {waited} seconds");
        int[] answers = await Task.WhenAll(many);
        Check.Equal((3, 27), (answers.Count(static status => status == 200), answers.Count(static status => status == 429)));
        await LimitSite.UntilAsync(() => site.Limits.PlacesTaken == 0, 5, "all places must come back", cancellationToken);
    }

    [Test]
    private static async Task The_real_program_stops_a_crowd_and_is_free_afterwards(CancellationToken cancellationToken)
    {
        await using WebSite site = await WebSite.OpenAsync(cancellationToken);
        Settings settings = new();
        int unfinished = settings.ConnectionsPerNetwork / 4;
        await LimitSite.UntilAsync(() => new AgniWatch.Live.LiveFolder(Path.Combine(site.Folder, "logs")).ReadState()?.Steps.Any(static step => step.Name == "own visit") == true, 10, "the website finished its own visit", cancellationToken);
        List<Socket> crowd = [];
        for (int i = 0; i < unfinished + 20; i++)
        {
            crowd.Add(await LimitSite.ComeAsync(site.Port, "GET /hel", cancellationToken));
        }

        bool[] closed = await Task.WhenAll(crowd.Select(visitor => LimitSite.IsClosedAsync(visitor, cancellationToken)));
        Check.Equal(20, closed.Count(static one => one));
        crowd.ForEach(static visitor => visitor.Dispose());
        int status = 0;
        for (int i = 0; i < 100 && status != 200; i++)
        {
            await Task.Delay(50, cancellationToken);
            status = await LimitSite.AskAsync(site.Port, "GET", "/hello", null, null, cancellationToken);
        }

        Check.Equal(200, status);
        IReadOnlyList<JsonElement> written = await site.LogAsync("WEB-0600", cancellationToken);
        Check.True(written.Count == 1 && written[0].GetProperty("detail").GetString()!.StartsWith("connections closed: unfinished", StringComparison.Ordinal), $"{written.Count} lines about limits");
    }

    private static string Title(int length) => $$"""{"title":"{{new string('a', length - 12)}}"}""";

    private static async Task SendLettersAsync(Socket visitor, CancellationToken cancellationToken)
    {
        try
        {
            while (await LimitSite.SendAsync(visitor, "a", cancellationToken))
            {
                await Task.Delay(1000, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }
}
