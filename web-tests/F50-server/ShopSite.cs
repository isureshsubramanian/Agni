using System.Net;
using Agni.Runtime;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Agni.Web.Tests.Server;

internal sealed class ShopSite : IAsyncDisposable
{
    public const int FilmSize = 20 * 1024 * 1024;

    public const string PartnerSite = "https://partner.example.com";

    private readonly DirectoryInfo _folder;

    private ShopSite(IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, SiteChoices choices, ShopState state)
    {
        State = state;
        _folder = Directory.CreateTempSubdirectory("agni-server-");
        File.WriteAllText(System.IO.Path.Combine(_folder.FullName, "index.html"), "<p>hello");
        File.WriteAllText(System.IO.Path.Combine(_folder.FullName, ".env"), "secret");
        File.WriteAllText(System.IO.Path.Combine(_folder.FullName, "later.html"), "x");
        using (FileStream film = File.Create(System.IO.Path.Combine(_folder.FullName, "film.bin")))
        {
            film.SetLength(FilmSize);
        }

        TimeProvider used = Clock;
        People = new SessionTable(used);
        Settings = new WebServerSettings
        {
            SiteNames = [RawClient.Site],
            OtherSites = [PartnerSite],
            Log = Log,
            Clock = used,
            WhoIsAsking = choices.Who ?? People,
            AtOnce = choices.AtOnce,
            PerVisitor = choices.PerVisitor,
            Proxies = choices.Proxies ?? [],
            HeadersTimeout = choices.HeadersTimeout ?? TimeSpan.FromSeconds(30),
            SlowDataGrace = choices.SlowDataGrace ?? TimeSpan.FromSeconds(5),
            SlowestAnswerBytesPerSecond = choices.SlowestAnswerBytesPerSecond,
            UploadFolder = _folder.FullName,
            Files =
            [
                new StaticFile("/app/index.html", System.IO.Path.Combine(_folder.FullName, "index.html"), "text/html; charset=utf-8"),
                new StaticFile("/app/film.bin", System.IO.Path.Combine(_folder.FullName, "film.bin"), "application/octet-stream"),
            ],
            Endpoints = choices.Endpoints ??
            [
                new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0)),
                new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0), Protocols: HttpProtocols.Http2),
            ],
        };
        Server = new WebServer(routes, answer, Settings);
    }

    public ManualClock Clock { get; } = new();

    public MemoryLog Log { get; } = new();

    public SessionTable People { get; }

    public WebServerSettings Settings { get; }

    public WebServer Server { get; }

    public ShopState State { get; }

    public string Folder => _folder.FullName;

    public int Port => Server.Addresses[0].Port;

    public int Http2Port => Server.Addresses[1].Port;

    public static async Task<ShopSite> StartShopAsync(CancellationToken cancellationToken, SiteChoices? choices = null)
    {
        var state = new ShopState();
        var routes = new ShopRoutes(state);
        var site = new ShopSite(routes.Routes, routes.Answer, choices ?? new SiteChoices(), state);
        await site.Server.StartAsync(cancellationToken).ConfigureAwait(false);
        return site;
    }

    public static async Task<ShopSite> StartAsync(IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, CancellationToken cancellationToken, SiteChoices? choices = null)
    {
        var site = new ShopSite(routes, answer, choices ?? new SiteChoices(), new ShopState());
        await site.Server.StartAsync(cancellationToken).ConfigureAwait(false);
        return site;
    }

    public Task<RawAnswer> Raw(string text, int milliseconds = 5000, CancellationToken cancellationToken = default) => RawClient.SendAsync(Port, text, milliseconds, cancellationToken);

    public Task<RawAnswer> Get(string address, string headers = "") => Raw(RawClient.Request("GET", address, headers));

    public Task<RawAnswer> Post(string address, string body, string headers = "", string? type = "application/json") =>
        Raw(RawClient.Request("POST", address, headers, body, type: type), 8000);

    public string SignIn(string user, string[]? roles = null, bool device = false) =>
        People.SignIn(new PersonSession(user, roles ?? [], Clock.GetUtcNow(), Clock.GetUtcNow(), device));

    public static string Cookie(string number) => "Cookie: __Host-session=" + number + "\r\nSec-Fetch-Site: same-origin\r\n";

    public async ValueTask DisposeAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Server.StopAsync(stop.Token).ConfigureAwait(false);
        await Server.DisposeAsync().ConfigureAwait(false);
        State.Dispose();
        _folder.Delete(recursive: true);
    }
}
