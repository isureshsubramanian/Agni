using System.Net;
using System.Text;
using Agni.Runtime;
using Agni.Web.Access;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.WebTesting;

internal sealed class RealServer : IAsyncDisposable
{
    private readonly Dictionary<string, WebTestVisitor> _people = new(StringComparer.Ordinal);
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });
    private readonly WebTestSites _sites = new();
    private readonly WebServer _server;
    private readonly WebTestAccounts _accounts;
    private readonly WebTestServer _names;
    private readonly string _address;

    private RealServer(Type entry, object settings, IPEndPoint at)
    {
        IReadOnlyList<WebRoute> routes = WebSite.Routes(entry, null, settings);
        Func<long, WebCall, Task> answer = WebSite.Method(entry, "Answer").CreateDelegate<Func<long, WebCall, Task>>();
        WebAccountsText accounts = AccountSite.Accounts(entry)!;
        var used = new WebServerSettings { SiteNames = ["localhost"], Log = UnusedLog.Instance, Endpoints = [new WebEndpoint(at)] };
        _accounts = new WebTestAccounts(accounts, AccountSite.Sender(entry, routes, accounts, answer, null, settings), _sites, used, null, routes);
        _server = new WebServer(AccountSite.Served(routes, accounts), answer, used, _accounts.Door);
        _names = new WebTestServer(entry, null, settings, new MemoryStream());
        _people[string.Empty] = _names.Visit();
        _address = "http://" + at;
    }

    public static async Task<RealServer> StartAsync(Type entry, object settings, CancellationToken cancellationToken)
    {
        var server = new RealServer(entry, settings, IPEndPoint.Parse(ServedSite.FreeAddress()));
        await server._server.StartAsync(cancellationToken).ConfigureAwait(false);
        return server;
    }

    public Task SignInAsync(string who, string email, string[] roles, bool fresh, CancellationToken cancellationToken)
    {
        WebTestVisitor visitor = _people[who] = _names.Visit();
        return _accounts.SignInAsync(new WebTestPerson(visitor, email, roles, fresh, new SourceLocation("main.agni", 1, 1)), cancellationToken);
    }

    public async Task<(int Status, string[] Headers, string Text)> SendAsync(string who, string method, string address, string? type, string body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(_address + address, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }));
        request.Headers.Host = "localhost";
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (_people[who].Cookies is { } cookies)
        {
            request.Headers.Add("Cookie", cookies);
        }

        if (type is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.Add("Content-Type", type);
        }

        using HttpResponseMessage answer = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string text = await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        string[] headers = [.. answer.Headers.NonValidated.Concat(answer.Content.Headers.NonValidated).Select(static header => header.Key + ":" + header.Value)];
        if (answer.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? written))
        {
            _people[who].Keep(written, DateTimeOffset.UtcNow);
        }

        return ((int)answer.StatusCode, headers, text);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _server.StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _server.DisposeAsync().ConfigureAwait(false);
        await _accounts.DisposeAsync().ConfigureAwait(false);
        await _names.DisposeAsync().ConfigureAwait(false);
        _sites.Dispose();
    }
}
