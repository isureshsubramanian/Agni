using System.Net;
using AgniWatch;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AgniWeb.Front;

internal sealed class VisitorLimits : IDisposable
{
    public const int MostCounters = 100_000;

    private const int PersonCounters = 20_000;
    private const int SharedPersonCounters = 1_000;
    private const int SharedNetworkCounters = 4_000;
    private static readonly TimeSpan SlowAllowed = TimeSpan.FromSeconds(5);

    private readonly Settings settings;
    private readonly RequestCounts personRequests;
    private readonly RequestCounts networkRequests;
    private readonly Places places;
    private readonly Places controls = new(1);
    private readonly Closings closings;
    private readonly KestrelClosings kestrelClosings;
    private readonly ConnectionGuard guard;

    public VisitorLimits(Settings settings, TimeProvider time, IEventLog log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
        personRequests = new RequestCounts(settings.RequestsPerMinutePerson, PersonCounters, SharedPersonCounters, time);
        networkRequests = new RequestCounts(settings.RequestsPerMinuteNetwork, MostCounters - PersonCounters - SharedPersonCounters - SharedNetworkCounters, SharedNetworkCounters, time);
        places = new Places(settings.Copies);
        closings = new Closings(log, time);
        kestrelClosings = new KestrelClosings(closings);
        guard = new ConnectionGuard(new Connections(settings.ConnectionsPerNetwork), closings, TimeSpan.FromSeconds(settings.IdleSeconds), time);
    }

    public int Counters => personRequests.Counters + networkRequests.Counters;

    public int OpenConnections => guard.Open;

    public int PlacesTaken => places.Taken;

    public int MostPlaces => places.Most;

    public static void Arrived(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Features.Get<ConnectionPlace>()?.Arrive();
    }

    public void SetUp(KestrelServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Limits.MaxRequestBodySize = settings.BodyBytes;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(settings.HeaderSeconds);
        options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(settings.IdleSeconds);
        options.Limits.MinRequestBodyDataRate = new MinDataRate(settings.SlowestBytesPerSecond, SlowAllowed);
        options.Limits.MinResponseDataRate = new MinDataRate(settings.SlowestBytesPerSecond, SlowAllowed);
        options.Limits.MaxConcurrentConnections = settings.Connections;
        options.Limits.MaxConcurrentUpgradedConnections = 0;
    }

    public void Guard(ListenOptions listen)
    {
        ArgumentNullException.ThrowIfNull(listen);
        listen.Use(next => context => guard.RunAsync(next, context));
    }

    public Refusal? Enter(IPAddress? from, string person)
    {
        ArgumentNullException.ThrowIfNull(person);
        Visitor visitor = Visitor.Of(from, person);
        int? wait = (visitor.IsPerson ? personRequests : networkRequests).Take(visitor);
        return wait is null ? null : new Refusal(429, "Too many requests. Please wait a moment.", Events.LimitReached, "requests a minute", RetryAfterSeconds: wait);
    }

    public Refusal? TakePlace(IPAddress? from, string person, out IDisposable? place)
    {
        ArgumentNullException.ThrowIfNull(person);
        return places.Take(Visitor.Of(from, person), out place);
    }

    internal Refusal? TakeControl(string person, out IDisposable? place)
    {
        ArgumentException.ThrowIfNullOrEmpty(person);
        return controls.Take(Visitor.Of(null, person), out place);
    }

    public void Dispose()
    {
        kestrelClosings.Dispose();
        closings.Dispose();
    }
}
