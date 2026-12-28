using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Tests.Access;

internal static class ProofTests
{
    [Test]
    private static Task One_missing_check_is_enough_for_a_no(CancellationToken cancellationToken)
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

        return Task.CompletedTask;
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
        foreach ((string what, bool badLog, Stream body, int status) in rows)
        {
            Site site = new(0, [new("GET", "/staff", "staff", [], [], 0)], [new("ann", ["staff"])]);
            People people = new([new TestPerson("ann", null!)]);
            ListLog log = new(badLog);
            StartOrder order = new(site, "", Path.GetTempPath(), "none", []);
            await using CopyPool copies = new(order, log);
            Settings settings = new();
            using VisitorLimits limits = new(settings, TimeProvider.System, log);
            Pipeline pipeline = new(settings, AddressBook.Read(site, settings).Book, people, limits, copies, log, 80);
            DefaultHttpContext context = Context(people.Keys[0].Key, body);
            await pipeline.HandleAsync(context);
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
            Pipeline pipeline = new(settings, AddressBook.Read(site, settings).Book, people, limits, copies, log, 80);
            DefaultHttpContext context = Context(people.Keys[0].Key, new MemoryStream());
            context.Request.Method = "POST";
            await pipeline.HandleAsync(context);
            Check.Equal(503, context.Response.StatusCode);
            Check.SameItems([Events.LogNotWritten.Number], log.Seen.Select(static one => one.Kind.Number), $"the log worked for {works} questions");
        }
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

    private static DefaultHttpContext Context(string key, Stream body)
    {
        DefaultHttpContext context = new();
        context.Request.Method = "GET";
        context.Request.Protocol = "HTTP/1.1";
        context.Request.Scheme = "http";
        context.Request.Path = "/staff";
        context.Request.Headers.Host = "localhost:80";
        context.Request.Headers.Authorization = "Bearer " + key;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = "/staff";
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
