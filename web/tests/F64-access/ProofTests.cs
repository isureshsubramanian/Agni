using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

namespace AgniWeb.Tests.Access;

internal static class ProofTests
{
    [Test]
    private static async Task One_missing_check_is_enough_for_a_no(CancellationToken cancellationToken)
    {
        Checks[] all = Enum.GetValues<Checks>();
        Check.Equal(all.Length, all.Distinct().Count());
        Check.True(all.Length >= 8, "a check was removed");
        Check.True(With(all).Complete, "all checks passed");
        Check.True(!new Proof().Complete, "nothing passed");
        foreach (Checks left in all)
        {
            Check.True(!With([.. all.Where(check => check != left)]).Complete, $"{left} was left out");
        }

        TestPerson owner = new("first", []);
        TestPerson second = new("second", []);
        SessionWork active = new(TimeProvider.System);
        foreach ((TestPerson actor, byte[]? target, bool denied) in new (TestPerson, byte[]?, bool)[]
        {
            (owner, [1], true), (owner, null, true), (owner, [2], false), (second, null, false),
        })
        {
            TaskCompletionSource<int> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<int> pending = active.RunAsync(owner, [1], static _ => Task.FromResult(true),
                stop => release.Task.WaitAsync(stop), cancellationToken);
            active.End(actor, target);
            release.SetResult(17);
            try
            {
                Check.Equal(17, await pending);
                Check.True(!denied, "only an active session can receive the completed response");
            }
            catch (AccessEndedException)
            {
                Check.True(denied, "an unrelated session was cancelled");
            }
        }

        foreach (bool during in new[] { false, true })
        {
            int probes = 0;
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await active.RunAsync(owner, [1], _ => Task.FromResult(Interlocked.Increment(ref probes) == 1),
                    stop => during ? new TaskCompletionSource<int>().Task.WaitAsync(stop) : Task.FromResult(1), limit.Token);
                Check.Fail("lost access during work or before sending");
            }
            catch (AccessEndedException)
            {
                Check.True(probes >= 2, "current access was checked again");
            }
        }

        Questions questions = new(TimeProvider.System, 1);
        QuestionState attempt = new("sign-in", "sample", 0, null);
        string? firstHandle = questions.Issue(attempt);
        Check.True(firstHandle is not null && questions.Issue(attempt) is null, "outstanding challenges are bounded");
        Check.True(questions.Take(firstHandle, "enroll") is null && questions.Take(firstHandle, "sign-in") is null, "one use even on a mismatch");
        string? secondHandle = questions.Issue(attempt);
        Check.True(questions.Take(secondHandle, "sign-in") == attempt && questions.Take(secondHandle, "sign-in") is null, "one use per question");
        People privatePeople = new([new("local", [])], passkeysOnly: true);
        Check.Equal(0, privatePeople.Keys.Count);
        Passkeys passkeys = new(4443);
        DefaultHttpContext context = new();
        (string Scheme, string Host, string? Origin, bool Allowed)[] sites =
        [
            ("http", "localhost:4443", "https://localhost:4443", false),
            ("https", "localhost:4444", "https://localhost:4443", false),
            ("https", "localhost:4443", null, false),
            ("https", "localhost:4443", "https://localhost:4444", false),
            ("https", "localhost:4443", "https://localhost:4443", true),
        ];
        foreach ((string scheme, string host, string? origin, bool allowed) in sites)
        {
            context.Request.Scheme = scheme;
            context.Request.Headers.Host = host;
            context.Request.Headers.Origin = origin;
            Check.Equal(allowed, passkeys.IsSite(context));
        }

        UserPasskeyInfo info = new([1, 2], [3], DateTimeOffset.UnixEpoch, 7, ["internal"], true, true, false, [4], [5]);
        StoredPasskey key = StoredPasskey.Save(42, info) ?? throw new CheckFailedException("Passkey record was lost.");
        Check.Equal("AQI", key.CredentialId);
        Check.Equal(7u, key.Restore()?.SignCount);
        foreach (StoredPasskey invalid in (StoredPasskey[])[key with { Person = 43 }, key with { CredentialId = "AgE" }, key with { Data = "{}" }])
        {
            Check.True(invalid.Restore() is null, "inconsistent passkey record");
        }

        PasskeyOptions registration = await passkeys.BeginRegistrationAsync(context, 42, "Ann", [key], cancellationToken);
        JsonElement creation = JsonElement.Parse(registration.OptionsJson);
        Check.Equal("localhost", creation.GetProperty("rp").GetProperty("id").GetString());
        Check.Equal("NDI", creation.GetProperty("user").GetProperty("id").GetString());
        Check.Equal("AQI", creation.GetProperty("excludeCredentials")[0].GetProperty("id").GetString());
        Check.Equal("required", creation.GetProperty("authenticatorSelection").GetProperty("userVerification").GetString());
        Check.Equal("required", creation.GetProperty("authenticatorSelection").GetProperty("residentKey").GetString());
        PasskeyOptions signIn = await passkeys.BeginSignInAsync(context, cancellationToken);
        JsonElement request = JsonElement.Parse(signIn.OptionsJson);
        Check.Equal("localhost", request.GetProperty("rpId").GetString());
        Check.Equal("required", request.GetProperty("userVerification").GetString());
        Check.True(creation.GetProperty("challenge").GetString() != request.GetProperty("challenge").GetString(), "distinct challenges");
        const string incomplete = """{"id":"AQI","rawId":"AQI","type":"public-key"}""";
        Check.Equal("AQI", Passkeys.CredentialId(incomplete));
        Check.True(Passkeys.CredentialId("""{"id":"AQI","rawId":"AgE"}""") is null, "conflicting credential IDs");
        Check.True(await passkeys.CompleteRegistrationAsync(context, 42, registration.State, incomplete, cancellationToken) is null, "no registration proof");
        Check.True(await passkeys.CompleteSignInAsync(context, key, signIn.State, incomplete, cancellationToken) is null, "no sign-in proof");
    }

    [Test]
    private static async Task A_check_that_throws_means_no(CancellationToken cancellationToken)
    {
        (string What, bool BadLog, Stream Body, int Status)[] rows =
        [
            ("the access check throws", false, new MemoryStream(), 500),
            ("the log throws too", true, new MemoryStream(), 500),
            ("the answer cannot be written", false, new BrokenStream(), 500),
        ];
        await Interrupted_answers_are_recordedAsync();
        foreach ((string what, bool badLog, Stream body, int status) in rows)
        {
            Site site = new(0, [new("GET", "/staff", "staff", [], [], 0)], [new("ann", ["staff"])]);
            People people = new([new TestPerson("ann", null!)]);
            ListLog log = new(badLog);
            StartOrder order = new(site, "", Path.GetTempPath(), "none", []);
            await using CopyPool copies = new(order, log);
            Settings settings = new();
            using VisitorLimits limits = new(settings, TimeProvider.System, log);
            Pipeline pipeline = new(settings, AddressBook.Read(site, settings).Book, people, limits, copies, TestVitals.Of(AddressBook.Read(site, settings).Book, log), new TrapAlarms(log), log, 80);
            DefaultHttpContext context = Context(people.Keys[0].Key, body);
            using var probe = new OperationProbe("Agni.Web");
            await pipeline.HandleAsync(context);
            probe.Expect(("web.request", "failed"));
            Check.Equal(status, context.Response.StatusCode, what);
            Check.Equal("no-store", context.Response.Headers.CacheControl.ToString(), what);
            if (body is not BrokenStream && body is MemoryStream written)
            {
                Check.Equal("Something went wrong.", JsonElement.Parse(Encoding.UTF8.GetString(written.ToArray())).GetProperty("title").GetString(), what);
            }

            if (!badLog)
            {
                Check.SameItems([Events.ProgramFailed.Number], log.Seen.Select(static one => one.Kind.Number), what);
                Check.SameItems([body is BrokenStream ? "unexpected ArgumentNullException, then unexpected InvalidOperationException" : "unexpected ArgumentNullException"], log.Seen.Select(static one => one.Detail), what);
            }
        }
    }

    [Test]
    private static async Task No_change_is_made_without_a_log(CancellationToken cancellationToken)
    {
        foreach (int works in (int[])[0, 1])
        {
            Site site = new(0, [new("POST", "/staff", "staff", [], [], 0)], [new("ann", ["staff"])]);
            People people = new(site.People);
            ListLog log = new(false) { Works = works };
            await using CopyPool copies = new(new StartOrder(site, "", Path.GetTempPath(), "none", []), log);
            Settings settings = new();
            using VisitorLimits limits = new(settings, TimeProvider.System, log);
            Pipeline pipeline = new(settings, AddressBook.Read(site, settings).Book, people, limits, copies, TestVitals.Of(AddressBook.Read(site, settings).Book, log), new TrapAlarms(log), log, 80);
            DefaultHttpContext context = Context(people.Keys[0].Key, new MemoryStream());
            context.Request.Method = "POST";
            await pipeline.HandleAsync(context);
            Check.Equal(503, context.Response.StatusCode);
            Check.SameItems([Events.LogNotWritten.Number], log.Seen.Select(static one => one.Kind.Number), $"the log worked for {works} questions");
        }
    }

    [Test]
    private static async Task A_left_out_check_or_a_change_in_progress_is_told_honestly(CancellationToken cancellationToken)
    {
        Site small = new(0, [new("GET", "/staff", "staff", [], [], 0)], [new("ann", ["staff"])]);
        foreach (Checks left in Enum.GetValues<Checks>())
        {
            People people = new(small.People);
            ListLog log = new(false);
            await using CopyPool copies = new(new StartOrder(small, "", Path.GetTempPath(), "none", []), log);
            Settings settings = new() { RequestSeconds = 2 };
            using VisitorLimits limits = new(settings, TimeProvider.System, log);
            Pipeline pipeline = new(settings, AddressBook.Read(small, settings).Book, people, limits, copies, TestVitals.Of(AddressBook.Read(small, settings).Book, log), new TrapAlarms(log), log, 80) { NewProof = () => new Proof(left) };
            DefaultHttpContext context = Context(people.Keys[0].Key, new MemoryStream());
            await pipeline.HandleAsync(context);
            Check.Equal((500, "a check was left out"), (context.Response.StatusCode, log.Seen.Single().Detail), left.ToString());
        }

        Site slow = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses, new("POST", "/slow", SiteAddress.SignedIn, [], [new("greeting", Field.TextKind, 0, 200, false)], 0)] };
        await using (WebSite site = await WebSite.OpenAsync(cancellationToken, slow, "copies = 2\nrequest_seconds = 1"))
        {
            RawAnswer late = await Raw.AskAsync(site, "POST", "/slow", cancellationToken, Raw.KeyLine(site, "ann"));
            Check.Equal(503, late.Status);
            Check.Contains("The change may have been made", late.Body);
        }

        await using WebSite one = await WebSite.OpenAsync(cancellationToken, slow, "copies = 1");
        using (Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            await socket.ConnectAsync(System.Net.IPAddress.Loopback, one.Port, cancellationToken);
            await socket.SendAsync(Encoding.ASCII.GetBytes(Raw.Head(one, "POST", "/slow", Raw.KeyLine(one, "ann"))), cancellationToken);
            await Task.Delay(500, cancellationToken);
        }

        for (int i = 0; i < 100 && (await one.LogAsync("WEB-0201", cancellationToken)).Count == 0; i++)
        {
            await Task.Delay(20, cancellationToken);
        }

        Check.Equal("the visitor left, the change may have been made", (await one.LogAsync("WEB-0201", cancellationToken)).Single().GetProperty("detail").GetString());
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string logs = Path.Combine(one.Folder, "logs");
        Check.Equal(200, (await one.SendAsync("GET", "/hello", null, null, cancellationToken)).Status);
        Task<RawAnswer> first = Raw.AskAsync(one, "POST", "/slow", cancellationToken, Raw.KeyLine(one, "ann"));
        await Task.Delay(500, cancellationToken);
        Task<RawAnswer> waiting = Raw.AskAsync(one, "POST", "/slow", cancellationToken, Raw.KeyLine(one, "ben"));
        await Task.Delay(500, cancellationToken);
        File.SetUnixFileMode(logs, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            Check.Equal(200, (await first).Status);
            RawAnswer refused = await waiting;
            Check.Equal(503, refused.Status);
            Check.Contains("Changes are not possible", refused.Body);
        }
        finally
        {
            File.SetUnixFileMode(logs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static async Task Interrupted_answers_are_recordedAsync()
    {
        Site site = new(0, [new("GET", "/staff", "staff", [], [], 0)], [new("ann", ["staff"])]);
        ListLog log = new(false);
        People people = new(site.People);
        await using CopyPool copies = new(new StartOrder(site, "", Path.GetTempPath(), "none", []), log);
        Settings settings = new();
        using VisitorLimits limits = new(settings, TimeProvider.System, log);
        DefaultHttpContext context = Context("wrong", new BrokenStream());
        HalfSent half = new() { Body = context.Response.Body };
        context.Features.Set<IHttpResponseFeature>(half);
        context.Features.Set<IHttpRequestLifetimeFeature>(half);
        (AddressBook book, IReadOnlyList<string> problems) = AddressBook.Read(site, settings);
        Check.Equal(0, problems.Count, string.Join(", ", problems));
        Pipeline pipeline = new(settings, book, people, limits, copies, TestVitals.Of(book, log), new TrapAlarms(log), log, 80);
        await pipeline.HandleAsync(context);
        Check.True(half.CutOff, "a half-sent answer is cut off");

        foreach ((string path, int status, string outcome) in new[] { (Vitals.HealthPath, 499, "cancelled"), ("/staff", 401, "refused") })
        {
            using var output = new MemoryStream();
            DefaultHttpContext gone = Context("wrong", output, path);
            if (path == Vitals.HealthPath)
            {
                gone.Request.Headers.Remove("Authorization");
                gone.Request.Body = new DisconnectAtEnd(gone);
            }
            else
            {
                gone.RequestAborted = new CancellationToken(canceled: true);
            }

            using var probe = new OperationProbe("Agni.Web");
            await pipeline.HandleAsync(gone);
            probe.Expect(("web.request", outcome));
            Check.Equal(status, log.Seen[^1].Status, path);
            Check.Equal(0L, output.Length, path);
        }
    }

    private sealed class DisconnectAtEnd(HttpContext context) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            context.RequestAborted = new CancellationToken(canceled: true);
            return ValueTask.FromResult(0);
        }
    }

    private sealed class HalfSent : HttpResponseFeature, IHttpRequestLifetimeFeature
    {
        public override bool HasStarted => Headers.Count > 0;
        public bool CutOff { get; private set; }
        public CancellationToken RequestAborted { get; set; }

        public void Abort() => CutOff = true;
    }

    private static Proof With(Checks[] checks)
    {
        Proof proof = new();
        foreach (Checks check in checks)
        {
            proof.Passed(check);
        }

        return proof;
    }

    private static DefaultHttpContext Context(string key, Stream body, string path = "/staff")
    {
        DefaultHttpContext context = new();
        context.Request.Method = "GET";
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Scheme = "http";
        context.Request.Path = path;
        context.Request.Headers.Host = "localhost:80";
        context.Request.Headers.Authorization = "Bearer " + key;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        context.Response.Body = body;
        return context;
    }

    private sealed class ListLog(bool broken) : IEventLog
    {
        public List<Happening> Seen { get; } = [];

        public int Works { get; set; } = int.MaxValue;

        public bool CanWrite => true;

        public bool CheckNow() => Works-- > 0;

        public void Write(Happening happening)
        {
            if (broken)
            {
                throw new InvalidOperationException("The log is broken.");
            }

            Seen.Add(happening);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BrokenStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The stream is broken.");
    }
}
