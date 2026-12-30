using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AgniWatch;
using AgniWeb.Front;
using Agni.TestRunner;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace AgniWeb.Tests.Limits;

internal sealed class KeptLog : IEventLog
{
    private readonly ConcurrentQueue<Happening> kept = new();

    public bool CanWrite => true;

    public IReadOnlyList<string> Details(EventKind kind) => [.. kept.Where(happening => happening.Kind == kind).Select(static happening => happening.Detail)];

    public void Write(Happening happening) => kept.Enqueue(happening);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class HandClock : TimeProvider
{
    private readonly List<HandTimer> timers = [];
    private TimeSpan now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => now.Ticks;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        HandTimer timer = new(this, () => callback(state));
        timer.Change(dueTime, period);
        timers.Add(timer);
        return timer;
    }

    public void Go(double seconds)
    {
        now += TimeSpan.FromSeconds(seconds);
        foreach (HandTimer timer in timers.ToArray())
        {
            timer.Look();
        }
    }

    private sealed class HandTimer(HandClock clock, Action action) : ITimer
    {
        private TimeSpan? at;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            at = dueTime < TimeSpan.Zero ? null : clock.now + dueTime;
            return true;
        }

        public void Look()
        {
            if (at <= clock.now)
            {
                at = null;
                action();
            }
        }

        public void Dispose() => at = null;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

internal sealed class LimitSite : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly CopyPool copies;
    private readonly People people;

    private LimitSite(WebApplication app, CopyPool copies, People people, VisitorLimits limits, KeptLog log, int port)
    {
        this.app = app;
        this.copies = copies;
        this.people = people;
        Limits = limits;
        Log = log;
        Port = port;
    }

    public VisitorLimits Limits { get; }

    public KeptLog Log { get; }

    public int Port { get; }

    private static Site Site { get; } = new(
        0,
        [
            new("GET", "/hello", SiteAddress.Everybody, [], [Text("greeting")], 0),
            new("GET", "/slow", SiteAddress.Everybody, [], [Text("greeting")], 0),
            new("POST", "/echo", SiteAddress.Everybody, [Text("title")], [Text("title")], 4_000_000),
        ],
        [new("ann", []), new("ben", [])]);

    public Vitals Vitals { get; private set; } = null!;

    public static async Task<LimitSite> OpenAsync(Settings settings, CancellationToken cancellationToken, MemoryWatch? memory = null)
    {
        StartOrder order = new(Site, "", AppContext.BaseDirectory, ProcessRun.DotnetPath(), [Path.Combine(AppContext.BaseDirectory, "AgniWeb.Tests.dll"), "--copy"]);
        KeptLog log = new();
        People people = new(Site.People);
        VisitorLimits limits = new(settings, TimeProvider.System, log);
        CopyPool copies = new(order, log);
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(options =>
        {
            RequestCheck.SetUp(options, settings);
            limits.SetUp(options);
            options.Listen(IPAddress.Loopback, 0, limits.Guard);
        });
        WebApplication app = builder.Build();
        (AddressBook book, IReadOnlyList<string> problems) = AddressBook.Read(Site, settings with { BodyBytes = 4_000_000 });
        Check.Equal(0, problems.Count, string.Join(" | ", problems));
        Pipeline? pipeline = null;
        app.Run(context => pipeline!.HandleAsync(context));
        await app.StartAsync(cancellationToken);
        int port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        Vitals vitals = TestVitals.Of(book, log, memory, settings.TargetMilliseconds);
        pipeline = new Pipeline(settings, book, people, limits, copies, vitals, new TrapAlarms(log), log, port);
        await copies.OpenAsync(settings.Copies, cancellationToken);
        await copies.Ready.WaitAsync(cancellationToken);
        return new LimitSite(app, copies, people, limits, log, port) { Vitals = vitals };
    }

    public Task<int> AskAsync(string method, string path, string? person, string? body, CancellationToken cancellationToken) =>
        AskAsync(Port, method, path, person is null ? null : people.Keys.Single(key => key.Name == person).Key, body, cancellationToken);

    public static async Task<int> AskAsync(int port, string method, string path, string? key, string? body, CancellationToken cancellationToken)
    {
        using Socket visitor = await ComeAsync(port, Text(method, path, body?.Length ?? 0, key) + body, cancellationToken);
        string answer = await ReadAsync(visitor, cancellationToken);
        return answer.Length > 12 ? int.Parse(answer.AsSpan(9, 3), System.Globalization.CultureInfo.InvariantCulture) : 0;
    }

    public static string Text(string method, string path, int length, string? key = null) =>
        $"{method} {path} HTTP/1.1\r\nHost: localhost\r\n{(key is null ? "" : $"Authorization: Bearer {key}\r\n")}{(length > 0 ? $"Sec-Fetch-Site: same-origin\r\nContent-Type: application/json\r\nContent-Length: {length}\r\n" : "")}\r\n";

    public static async Task<Socket> ComeAsync(int port, string text, CancellationToken cancellationToken)
    {
        Socket visitor = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ReceiveBufferSize = 4096 };
        try
        {
            await visitor.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        }
        catch (SocketException problem) when (problem.SocketErrorCode == SocketError.ConnectionReset)
        {
            return visitor;
        }

        await SendAsync(visitor, text.Replace("Host: localhost\r\n", $"Host: localhost:{port}\r\n", StringComparison.Ordinal), cancellationToken);
        return visitor;
    }

    public static async Task<bool> SendAsync(Socket visitor, string text, CancellationToken cancellationToken)
    {
        try
        {
            ReadOnlyMemory<byte> rest = Encoding.ASCII.GetBytes(text);
            while (rest.Length > 0)
            {
                rest = rest[await visitor.SendAsync(rest, cancellationToken)..];
            }

            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public static async Task<string> ReadAsync(Socket visitor, CancellationToken cancellationToken)
    {
        byte[] some = new byte[8192];
        try
        {
            return Encoding.ASCII.GetString(some, 0, await visitor.ReceiveAsync(some, cancellationToken));
        }
        catch (SocketException)
        {
            return "";
        }
    }

    public static async Task<bool> IsClosedAsync(Socket visitor, CancellationToken cancellationToken)
    {
        using CancellationTokenSource moment = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        moment.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            return (await ReadAsync(visitor, moment.Token)).Length == 0;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public static async Task<double> UntilAsync(Func<bool> done, double seconds, string what, CancellationToken cancellationToken)
    {
        long begin = TimeProvider.System.GetTimestamp();
        while (!done())
        {
            Check.True(TimeProvider.System.GetElapsedTime(begin).TotalSeconds < seconds, what);
            await Task.Delay(20, cancellationToken);
        }

        return TimeProvider.System.GetElapsedTime(begin).TotalSeconds;
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        await copies.DisposeAsync();
        Limits.Dispose();
    }

    private static Field Text(string name) => new(name, Field.TextKind, 0, 4_000_000, false);
}
