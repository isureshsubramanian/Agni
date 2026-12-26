using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Agni.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.DependencyInjection;

namespace Agni.Web;

public sealed class WebServer : IAsyncDisposable
{
    public const string LineFeedSwitch = "Microsoft.AspNetCore.Server.Kestrel.DisableHttp1LineFeedTerminators";

    private readonly RequestLayer _layer;
    private readonly WebApplication _application;
    private readonly WebServerSettings _settings;
    private readonly UploadRemover _uploads;
    private readonly IDisposable _watching;

    public WebServer(IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, WebServerSettings settings)
        : this(routes, answer, settings, null)
    {
    }

    internal WebServer(IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, WebServerSettings settings, Access.AccountDoor? door)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(settings);
        var problems = new List<string>(RouteCheck.Problems(door is null ? routes : [.. routes, .. door.Routes]));
        problems.AddRange(settings.Problems());
        if (problems.Count > 0)
        {
            throw new ArgumentException("The web server cannot start: " + string.Join("; ", problems), nameof(settings));
        }

        _settings = settings;
        var log = new GuardedLog(settings.Log, settings.Clock);
        var refused = new RefusedLog(log, settings.Clock);
        _uploads = new UploadRemover(log, settings.Clock);
        _layer = new RequestLayer(routes, answer, settings, log, refused, _uploads, door);
        AppContext.SetSwitch(LineFeedSwitch, true);
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        builder.WebHost.UseSockets(static options => options.CreateBoundListenSocket = Listener);
        builder.WebHost.ConfigureKestrel(Configure);
        _application = builder.Build();
        _application.Run(HandleAsync);
        _watching = new UnreadableRequests(log, refused, settings.Clock).Watch(_application.Services.GetRequiredService<DiagnosticListener>());
    }

    public IReadOnlyList<Uri> Addresses => [.. _application.Urls.Select(static address => new Uri(address))];

    internal RequestLayer Layer => _layer;

    internal HealthAnswers? Health { get; init; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await Task.Run(() => _uploads.RemoveOld(_settings.UploadFolder, cancellationToken), cancellationToken).ConfigureAwait(false);
        await _application.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) => _application.StopAsync(cancellationToken);

    public Task HandleAsync(HttpContext context) =>
        Health is { } health && HealthAnswers.Handles(context) ? health.AnswerAsync(context) : _layer.HandleAsync(context);

    public async ValueTask DisposeAsync()
    {
        await _application.DisposeAsync().ConfigureAwait(false);
        _watching.Dispose();
        _uploads.Dispose();
    }

    private static Socket Listener(EndPoint endpoint)
    {
        try
        {
            return SocketTransportOptions.CreateDefaultBoundListenSocket(endpoint);
        }
        catch (SocketException refused)
        {
            throw new ListenRefusedException(endpoint, refused);
        }
    }

    private void Configure(KestrelServerOptions options)
    {
        options.AddServerHeader = false;
        options.AllowSynchronousIO = false;
        options.Limits.MaxRequestBodySize = _settings.Limits.Body;
        options.Limits.MaxConcurrentConnections = 10_000;
        options.Limits.MaxConcurrentUpgradedConnections = 0;
        options.Limits.RequestHeadersTimeout = _settings.HeadersTimeout;
        options.Limits.MinRequestBodyDataRate = new MinDataRate(_settings.SlowestBytesPerSecond, _settings.SlowDataGrace);
        options.Limits.MinResponseDataRate = new MinDataRate(_settings.SlowestAnswerBytesPerSecond, _settings.SlowDataGrace);
        foreach (WebEndpoint endpoint in _settings.Endpoints)
        {
            options.Listen(endpoint.At, listen =>
            {
                listen.Protocols = endpoint.UsedProtocols;
                if (endpoint.Certificate is not null)
                {
                    listen.UseHttps(https =>
                    {
                        https.ServerCertificate = endpoint.Certificate;
                        https.ServerCertificateChain = endpoint.Chain;
                    });
                }
            });
        }
    }
}
