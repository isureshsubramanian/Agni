using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgniWatch;
using AgniWeb.Data.Checks;
using AgniWeb.Front;
using Agni.TestRunner;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Tests.Limits;

internal static class CounterTests
{
    private static readonly Settings Small = new() { RequestsPerMinutePerson = 3, RequestsPerMinuteNetwork = 5 };

    [Test]
    private static async Task Requests_in_every_minute_stay_at_the_limit(CancellationToken cancellationToken)
    {
        {
            var eligible = DateTimeOffset.UnixEpoch;
            (DeliveryOutcome Outcome, int Attempts, int Limit, int Seconds, RetryDecision Expected)[] deliveryRows =
            [
                (DeliveryOutcome.Delivered, 3, 3, 0, RetryDecision.Delivered),
                (DeliveryOutcome.PermanentFailure, 1, 3, 1, RetryDecision.PermanentFailure),
                (DeliveryOutcome.TemporaryFailure, 1, 3, -1, RetryDecision.Wait),
                (DeliveryOutcome.TemporaryFailure, 2, 3, 0, RetryDecision.Due),
                (DeliveryOutcome.TemporaryFailure, 2, 3, 1, RetryDecision.Due),
                (DeliveryOutcome.TemporaryFailure, 3, 3, 1, RetryDecision.Exhausted),
                (DeliveryOutcome.TemporaryFailure, 1, 0, 0, RetryDecision.Exhausted),
                (DeliveryOutcome.Unknown, 1, 3, 1, RetryDecision.Unresolved),
                ((DeliveryOutcome)99, 1, 3, 1, RetryDecision.Unresolved),
            ];
            foreach (var row in deliveryRows)
            {
                var at = eligible.AddSeconds(row.Seconds).ToOffset(TimeSpan.FromMinutes(330));
                Check.Equal(row.Expected, DeliveryRetry.Decide(row.Outcome, row.Attempts, row.Limit, eligible, at));
            }

            foreach ((string address, int attempts, int perMinute, bool testPin, bool accepted) in new[]
            {
                ("https://mail.example.invalid/send", 1, 1, false, true),
                ("http://mail.example.invalid/send", 1, 1, false, false),
                ("https://user@mail.example.invalid/send", 1, 1, false, false),
                ("https://mail.example.invalid/send#fragment", 1, 1, false, false),
                ("https://mail.example.invalid/send", 0, 1, false, false),
                ("https://mail.example.invalid/send", 1, 0, false, false),
                ("https://mail.example.invalid/send", 1, 1, true, false),
                ("https://localhost.example.invalid/send", 1, 1, true, false),
            })
            {
                bool valid = true;
                try
                {
                    using AccountDelivery delivery = new(RowProvider.Sqlite, static (_, _) => throw new InvalidOperationException(),
                        new Dictionary<string, string>(StringComparer.Ordinal), new Uri(address), attempts, perMinute, TimeProvider.System, testPin ? [1] : null);
                }
                catch (ArgumentException)
                {
                    valid = false;
                }

                Check.Equal(accepted, valid, address);
            }

            HandClock sweepClock = new();
            NoticeSweep sweep = new(sweepClock);
            foreach ((double seconds, bool due, int removed) in new[]
            {
                (0d, true, 32), (0d, true, 1), (59d, false, 0), (1d, true, 0), (0d, false, 0), (60d, true, 32),
            })
            {
                sweepClock.Go(seconds);
                Check.Equal(due, sweep.TryBegin());
                if (due)
                {
                    Check.True(!sweep.TryBegin(), "Only one sweep per sender.");
                    sweep.Complete(removed);
                }
            }

            foreach (string engine in new[] { "Sqlite", "Postgres", "SqlServer" })
            {
                var programSql = ReviewedProgramNotices.ProposedCommands(engine);
                ReviewedProgramNotices? Review(IReadOnlyDictionary<string, string> sql) =>
                    ReviewedProgramNotices.Open(engine, sql, static (_, _) => throw new InvalidOperationException());
                var program = Review(programSql) ?? throw new InvalidDataException();
                foreach (string command in programSql.Keys)
                {
                    Dictionary<string, string> proposed = new(programSql, StringComparer.OrdinalIgnoreCase);
                    proposed.Remove(command);
                    Check.True(Review(proposed) is null, command);
                    proposed.Add(command.ToUpperInvariant(), programSql[command]);
                    Check.True(Review(proposed) is null, command);
                    proposed.Remove(command);
                    proposed.Add(command, programSql[command] + " ");
                    Check.True(Review(proposed) is null, command);
                }

                foreach (string cursor in new[] { "", "page", Guid.Empty.ToString("N"), new string('A', 32) })
                {
                    try
                    {
                        await program.ListAsync(cursor, cancellationToken);
                        Check.True(false, engine);
                    }
                    catch (ArgumentException error) when (error.ParamName == "afterReference")
                    {
                    }
                }

                var reviewed = ReviewedNoticeService.ProposedCommands(engine);
                var held = ReviewedNoticeService.Open(engine, reviewed, static (_, _) => throw new InvalidOperationException());
                Check.True(held is not null, engine);
                var changed = new Dictionary<string, string>(reviewed, StringComparer.Ordinal) { ["held"] = "select 1" };
                Check.True(ReviewedNoticeService.Open(engine, changed, static (_, _) => throw new InvalidOperationException()) is null, engine);
                foreach (string missing in new[] { "notice-slot", "notice-prune" })
                {
                    var old = new Dictionary<string, string>(ReviewedAccountService.ProposedCommands(engine), StringComparer.Ordinal);
                    Check.True(old.Remove(missing), engine);
                    Check.True(ReviewedAccountService.Open(engine, old, static (_, _) => throw new InvalidOperationException()) is null, engine);
                }

                changed = new(reviewed, StringComparer.Ordinal) { ["outcome"] = "update agni_messages set state = @p1" };
                Check.True(ReviewedNoticeService.Open(engine, changed, static (_, _) => throw new InvalidOperationException()) is null, engine);
                const string valid = "00000000000000000000000000000001";
                foreach ((string reference, long attempt, NoticeResolution decision, bool stopped) in new[]
                {
                    ("", 1L, NoticeResolution.ConfirmedAccepted, true),
                    (Guid.Empty.ToString("N"), 1L, NoticeResolution.ConfirmedAccepted, true),
                    (valid, 0L, NoticeResolution.ConfirmedNotAccepted, true),
                    (valid, 1L, NoticeResolution.Unknown, true),
                    (valid, 1L, (NoticeResolution)99, true),
                    (valid, 1L, NoticeResolution.ConfirmedNotAccepted, false),
                    (valid, 1L, NoticeResolution.ConfirmedAccepted, false),
                })
                {
                    Check.True(!await program.ResolveAsync(reference, attempt, decision, stopped, cancellationToken), engine);
                    Check.True(!await held!.ResolveAsync(reference, attempt, decision, stopped, cancellationToken), engine);
                }
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            using ECDsa clientKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CertificateRequest client = new("CN=delivery-client", clientKey, HashAlgorithmName.SHA256);
            CertificateRequest server = new("CN=localhost", serverKey, HashAlgorithmName.SHA256);
            SubjectAlternativeNameBuilder names = new();
            names.AddDnsName("localhost");
            server.CertificateExtensions.Add(names.Build());
            using X509Certificate2 unmarked = client.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
            client.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.2") }, false));
            server.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            using X509Certificate2 sender = client.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
            using X509Certificate2 expired = client.CreateSelfSigned(now.AddDays(-2), now.AddDays(-1));
            using X509Certificate2 receiver = server.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(10));
            using X509Certificate2 future = server.CreateSelfSigned(now.AddDays(1), now.AddDays(2));
            using X509Certificate2 publicOnly = X509CertificateLoader.LoadCertificate(sender.RawData);
            using X509Certificate2 pin = X509CertificateLoader.LoadCertificate(receiver.RawData);
            Uri endpoint = new("https://localhost/notices");
            var commands = ReviewedAccountService.ProposedCommands("Sqlite");
            ReviewedAccountService accounts = ReviewedAccountService.Open("Sqlite", commands, static (_, _) => throw new InvalidOperationException())!;
            var expiry = ReviewedProgramNotices.Open("Sqlite", ReviewedProgramNotices.ProposedCommands("Sqlite"),
                static (_, _) => throw new InvalidOperationException())!;
            foreach ((string what, Uri destination, X509Certificate2? identity, X509Certificate2? service, bool accepted) in
                new (string, Uri, X509Certificate2?, X509Certificate2?, bool)[]
                {
                    ("operator sender", endpoint, sender, pin, true),
                    ("plain HTTP", new("http://localhost/notices"), sender, pin, false),
                    ("wrong host", new("https://mail.example.invalid/notices"), sender, pin, false),
                    ("missing client", endpoint, null, pin, false),
                    ("missing service", endpoint, sender, null, false),
                    ("missing private key", endpoint, publicOnly, pin, false),
                    ("missing client purpose", endpoint, unmarked, pin, false),
                    ("server used as client", endpoint, receiver, pin, false),
                    ("client used as server", endpoint, sender, sender, false),
                    ("expired client", endpoint, expired, pin, false),
                    ("future service", endpoint, sender, future, false),
                })
            {
                bool valid = true;
                try
                {
                    using AccountDelivery delivery = accounts.CreateOperatorSender(destination, 1, 1, identity!, service!);
                }
                catch (ArgumentException)
                {
                    valid = false;
                }

                Check.Equal(accepted, valid, what);
                valid = true;
                try
                {
                    using ProgramNoticeDelivery delivery = expiry.CreateSender(destination, 1, 1, identity!, service!);
                }
                catch (ArgumentException)
                {
                    valid = false;
                }

                Check.Equal(accepted, valid, what);
            }
        }

        (string Name, string First, string FirstPerson, string Second, string SecondPerson, int Most, bool Shared)[] rows =
        [
            ("one network", "203.0.113.7", "", "203.0.113.7", "", 5, true),
            ("another network", "203.0.113.7", "", "203.0.113.8", "", 5, false),
            ("IPv4 inside IPv6", "203.0.113.7", "", "::ffff:203.0.113.7", "", 5, true),
            ("the same /64", "2001:db8:1:2::1", "", "2001:db8:1:2:ffff::9", "", 5, true),
            ("another /64", "2001:db8:1:2::1", "", "2001:db8:1:3::1", "", 5, false),
            ("a person at two places", "203.0.113.7", "ann", "2001:db8::1", "ann", 3, true),
            ("two persons at one place", "203.0.113.7", "ann", "203.0.113.7", "ben", 3, false),
            ("a person and the network", "203.0.113.7", "ann", "203.0.113.7", "", 3, false),
        ];
        foreach ((string name, string first, string firstPerson, string second, string secondPerson, int most, bool shared) in rows)
        {
            HandClock clock = new();
            using VisitorLimits limits = new(Small, clock, new KeptLog());
            for (int i = 0; i < most; i++)
            {
                Check.True(limits.Enter(IPAddress.Parse(first), firstPerson) is null, $"{name}: request {i + 1} must be let in");
            }

            Refusal? tooMany = limits.Enter(IPAddress.Parse(first), firstPerson);
            Check.Equal((429, Events.LimitReached, "requests a minute"), (tooMany!.Status, tooMany.Kind, tooMany.Detail), name);
            Check.Equal(shared, limits.Enter(IPAddress.Parse(second), secondPerson) is not null, name);
            int wait = tooMany.RetryAfterSeconds!.Value;
            Check.True(wait is >= 60 and <= 65, $"{name}: wait {wait}");
            clock.Go(wait - 1);
            Check.True(limits.Enter(IPAddress.Parse(first), firstPerson) is not null, $"{name}: one second too early");
            clock.Go(1);
            Check.True(limits.Enter(IPAddress.Parse(first), firstPerson) is null, $"{name}: after the wait");
        }

        HandClock hours = new();
        using VisitorLimits sliding = new(Small, hours, new KeptLog());
        Queue<int> letIn = new();
        int allLetIn = 0;
        for (int second = 0; second < 600; second++, hours.Go(1))
        {
            if (sliding.Enter(IPAddress.Loopback, "") is null)
            {
                letIn.Enqueue(second);
                allLetIn++;
            }

            while (letIn.Count > 0 && letIn.Peek() <= second - 60)
            {
                letIn.Dequeue();
            }

            Check.True(letIn.Count <= 5, $"{letIn.Count} requests in the minute before second {second}");
        }

        Check.True(allLetIn >= 45, $"only {allLetIn} requests were let in in ten minutes");

        HandClock attemptsClock = new();
        SignInBrake brake = new(attemptsClock, 2);
        DefaultHttpContext firstVisit = new();
        Check.True(brake.Begin(firstVisit) is null, "require an encrypted visit");
        firstVisit.Request.Scheme = "https";
        SignInBrake.Browser firstBrowser = brake.Begin(firstVisit) ?? throw new CheckFailedException("Missing browser.");
        string cookie = firstVisit.Response.Headers.SetCookie.ToString();
        Check.True(cookie.StartsWith("__Host-AgniBrowser=", StringComparison.Ordinal)
            && cookie.EndsWith("; Path=/; Secure; HttpOnly; SameSite=Strict", StringComparison.Ordinal), "protected browser cookie");
        DefaultHttpContext nextVisit = new();
        nextVisit.Request.Scheme = "https";
        nextVisit.Request.Headers.Cookie = cookie[..cookie.IndexOf(';', StringComparison.Ordinal)];
        for (int asked = 0; asked < 6; asked++)
        {
            Check.True(ReferenceEquals(firstBrowser, brake.Begin(nextVisit)), "options reuse the browser");
        }

        Check.True(ReferenceEquals(firstBrowser, brake.Get(nextVisit)), "proof finds the same browser");
        DefaultHttpContext otherVisit = new();
        otherVisit.Request.Scheme = "https";
        Check.True(brake.Get(otherVisit) is null, "a proof cannot create a browser");
        SignInBrake.Browser otherBrowser = brake.Begin(otherVisit) ?? throw new CheckFailedException("Missing other browser.");
        (double After, int Delay)[] failures = [(0, 0), (15, 0), (15, 0), (15, 0), (15, 0), (0, 30)];
        foreach ((double after, int delay) in failures)
        {
            attemptsClock.Go(after);
            Check.Equal(delay, brake.Fail(firstBrowser), "only failures within the last minute count");
        }

        Check.Equal(0, brake.DelaySeconds(otherBrowser), "another browser can still sign in");
        Check.True(brake.Begin(otherVisit) is null, "a full table keeps active pauses");
        attemptsClock.Go(0.5);
        brake.Success(firstBrowser);
        Check.Equal(30, brake.DelaySeconds(firstBrowser), "a late success cannot shorten a pause");
        attemptsClock.Go(29);
        Check.Equal(1, brake.Fail(firstBrowser), "a late failure cannot extend a pause");
        attemptsClock.Go(0.5);
        Check.Equal(0, brake.DelaySeconds(firstBrowser), "the pause ends after thirty seconds");
        brake.Success(firstBrowser);
        foreach (int delay in (int[])[0, 0, 0, 0, 30])
        {
            Check.Equal(delay, brake.Fail(firstBrowser), "a successful sign-in clears past failures");
        }

        attemptsClock.Go(120);
        Check.True(brake.Get(nextVisit) is null && brake.Begin(otherVisit) is not null, "inactive slots are reused");

    }

    [Test]
    private static Task Invented_visitors_neither_fill_the_memory_nor_help_anybody(CancellationToken cancellationToken)
    {
        HandClock clock = new();
        using VisitorLimits limits = new(Small, clock, new KeptLog());
        IPAddress stopped = IPAddress.Parse("203.0.113.7");
        IPAddress half = IPAddress.Parse("203.0.113.8");
        Fill(limits, stopped, 5);
        Fill(limits, half, 3);
        long before = GC.GetTotalMemory(forceFullCollection: true);
        byte[] address = new byte[16];
        address[0] = 0x20;
        for (int i = 0; i < 100_000; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(address.AsSpan(4), i);
            limits.Enter(new IPAddress(address), "");
        }

        long grown = GC.GetTotalMemory(forceFullCollection: true) - before;
        Check.True(grown < 40_000_000, $"the memory grew by {grown} bytes");
        Check.True(limits.Counters is > 70_000 and <= VisitorLimits.MostCounters, $"{limits.Counters} counters");
        Check.True(limits.Enter(stopped, "") is not null, "a stopped network must stay stopped");
        Fill(limits, half, 2);
        Check.True(limits.Enter(half, "") is not null, "a counter must not begin again");
        Check.True(limits.Enter(stopped, "ann") is null, "a person must still get in");
        int others = Enumerable.Range(0, 100).Count(i => limits.Enter(IPAddress.Parse($"198.51.100.{i}"), "") is null);
        Check.True(others > 0, "new visitors must not all be stopped");
        clock.Go(66);
        Check.True(limits.Enter(stopped, "") is null, "after the attack the network gets in");
        Check.True(limits.Enter(stopped, "ann") is null, "after the attack the person gets in");
        Check.Equal(2, limits.Counters);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Places_are_shared_and_always_come_back(CancellationToken cancellationToken)
    {
        foreach ((int copies, int forOne, int all) in new[] { (1, 1, 5), (2, 1, 10), (4, 3, 20), (8, 7, 40), (32, 31, 160) })
        {
            using VisitorLimits limits = new(new Settings { Copies = copies }, new HandClock(), new KeptLog());
            List<IDisposable> places = [];
            for (int i = 0; i < all; i++)
            {
                Check.True(limits.TakePlace(IPAddress.Loopback, $"person {i / forOne}", out IDisposable? place) is null, $"{copies} copies: place {i + 1}");
                places.Add(place!);
                if ((i + 1) % forOne == 0 && i + 1 < all)
                {
                    Refusal? own = limits.TakePlace(null, $"person {i / forOne}", out IDisposable? none);
                    Check.Equal((429, "places for one visitor", true), (own!.Status, own.Detail, none is null));
                }
            }

            Check.True(limits.TakeControl("person 0", out IDisposable? control) is null, "sign-out while application places are full");
            Check.True(limits.TakeControl("person 0", out _) is { Status: 429 }, "session controls are also bounded");
            control!.Dispose();
            Refusal? full = limits.TakePlace(IPAddress.Loopback, "", out _);
            Check.Equal((503, "places"), (full!.Status, full.Detail));
            places[0].Dispose();
            places[0].Dispose();
            Check.Equal(all - 1, limits.PlacesTaken);
            Check.True(limits.TakePlace(IPAddress.Loopback, "", out IDisposable? free) is null, "a free place must be given");
            Check.True(limits.TakePlace(IPAddress.IPv6Loopback, "", out _) is not null, "a place given back twice counts once");
            places.Add(free!);
            places.ForEach(static place => place.Dispose());
            Check.Equal(0, limits.PlacesTaken);
        }
        return Task.CompletedTask;
    }

    [Test]
    private static Task Closings_are_logged_once_in_ten_seconds_with_their_number(CancellationToken cancellationToken)
    {
        HandClock clock = new();
        KeptLog log = new();
        using Closings closings = new(log, clock);
        closings.Count("header time");
        clock.Go(0);
        for (int i = 0; i < 1000; i++)
        {
            closings.Count(i % 4 == 0 ? "connections" : "header time");
        }

        clock.Go(9);
        Check.SameItems(["connections closed: header time 1"], log.Details(Events.LimitReached));
        clock.Go(1);
        closings.Count("header time");
        closings.Dispose();
        closings.Count("header time");
        Check.SameItems(["connections closed: header time 1", "connections closed: connections 250, header time 750", "connections closed: header time 1"], log.Details(Events.LimitReached));
        foreach ((string? reason, bool silent, string? limit) in new[]
        {
            ("keep_alive_timeout", true, "no request sent"),
            ("keep_alive_timeout", false, null),
            ("min_response_data_rate", false, "speed of taken data"),
            ("max_concurrent_connections_exceeded", false, "connections"),
            (null, false, (string?)null),
        })
        {
            Check.Equal(limit, KestrelClosings.LimitOf(reason, silent), reason);
        }
        return Task.CompletedTask;
    }

    private static void Fill(VisitorLimits limits, IPAddress from, int times)
    {
        for (int i = 0; i < times; i++)
        {
            Check.True(limits.Enter(from, "") is null, $"{from}: request {i + 1}");
        }
    }
}
