using System.Collections.Concurrent;
using System.Net;
using Agni.Runtime;
using Agni.Web.Access;

namespace Agni.Web;

internal sealed class WebTestServer : IAsyncDisposable
{
    public const string SiteName = "localhost";

    private const int LongestRequestLine = 8 * 1024;

    private static readonly TimeSpan s_quietLimit = TimeSpan.FromMinutes(1);

    private readonly ConcurrentQueue<WebTestPerson> _arriving = new();
    private readonly SemaphoreSlim _signingIn = new(1);
    private readonly WebLog _log;
    private readonly WebServer _server;
    private readonly WebServerSettings _settings;
    private readonly WebTestAccounts? _accounts;
    private int _visitors;

    public WebTestServer(Type entry, AgniDatabase? database, object? settings, Stream log)
    {
        IReadOnlyList<WebRoute> routes = WebSite.Routes(entry, database, settings);
        Func<long, WebCall, Task> answer = WebSite.Method(entry, "Answer").CreateDelegate<Func<long, WebCall, Task>>();
        WebAccountsText? accounts = AccountSite.Accounts(entry);
        _log = new WebLog(log, new WebRoutes(routes.Select(static route => route.PathTemplate).Concat(accounts is null ? [] : AccountDoor.Addresses)));
        var used = new WebServerSettings { SiteNames = [SiteName], Log = new WebLogLines(_log) };
        _settings = StaticSite.FilesOf(entry) is { Count: > 0 } files ? used.WithFiles(files) : used;
        _accounts = accounts is null ? null
            : new WebTestAccounts(accounts, AccountSite.Sender(entry, routes, accounts, answer, database, settings), Sites, _settings, database, routes);
        _server = new WebServer(AccountSite.Served(routes, accounts), answer, _settings, _accounts?.Door);
    }

    public WebTestSites Sites { get; } = new();

    public WebTestVisitor Visit()
    {
        int number = Interlocked.Increment(ref _visitors);
        return new WebTestVisitor(this, new IPAddress([127, (byte)(1 + ((number >> 16) & 63)), (byte)((number >> 8) & 255), (byte)(number & 255)]));
    }

    public void SignIn(WebTestPerson person) => _arriving.Enqueue(person);

    public Task QuietAsync(CancellationToken cancellationToken) => _log.DrainAsync(cancellationToken);

    public async Task<string> SendAsync(WebTestVisitor visitor, string method, string address, string? contentType, string body, SourceLocation location, CancellationToken cancellationToken)
    {
        await SignInArrivedAsync(cancellationToken).ConfigureAwait(false);
        if (method.Length + address.Length + " ".Length + " HTTP/1.1\r\n".Length > LongestRequestLine)
        {
            return WebTestAnswer.Make(414, [KeyValuePair.Create("Content-Length", "0"), KeyValuePair.Create("Connection", "close")], string.Empty);
        }

        using var exchange = new WebTestExchange(method, address, visitor.Address, visitor.Cookies, visitor.Key, contentType, body);
        await AnswerAsync(exchange).ConfigureAwait(false);
        await WorkIsDoneAsync(cancellationToken).ConfigureAwait(false);
        visitor.Keep(exchange.SetCookies, _settings.Clock.GetUtcNow());
        await QuietAsync(cancellationToken).ConfigureAwait(false);
        if (Sites.Missing is { } site)
        {
            ProgramStop.Stop(StopKind.WebTestStopped, location,
                $"the program called {site} in a test, and a test never calls another site. Say what it answers before the request: shop.pretend(\"{site}\", \"\\{{}}\")");
        }

        if (exchange.WasCut)
        {
            ProgramStop.Stop(StopKind.WebTestStopped, location, $"the server cut the connection before the answer to {method} was complete; its log line says why");
        }

        return WebTestAnswer.Make(exchange.Status, exchange.Headers, exchange.Text);
    }

    internal async Task<long> EnterAsync(WebTestPerson person, CancellationToken cancellationToken) =>
        _accounts is null ? throw new InvalidOperationException("Nobody signs in to this program.") : await _accounts.SignInAsync(person, cancellationToken).ConfigureAwait(false);

    internal async Task<EdgeReply> AskAsync(WebTestVisitor visitor, EdgeRequest request, CancellationToken cancellationToken)
    {
        using var exchange = new WebTestExchange(request.Method, request.Address, visitor.Address, visitor.Cookies, visitor.Key, request.ContentType, request.Body);
        exchange.Add(request.Headers, request.DeclaredLength);
        await AnswerAsync(exchange).WaitAsync(cancellationToken).ConfigureAwait(false);
        await QuietAsync(cancellationToken).ConfigureAwait(false);
        return new EdgeReply(exchange.Status, exchange.Text, exchange.WasCut, Sites.Missing,
            exchange.Headers.Where(static header => header.Key is not "Set-Cookie").Select(static header => header.Value).ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync().ConfigureAwait(false);
        if (_accounts is not null)
        {
            await _accounts.DisposeAsync().ConfigureAwait(false);
        }

        await _log.DisposeAsync().ConfigureAwait(false);
        Sites.Dispose();
        _signingIn.Dispose();
    }

    private async Task AnswerAsync(WebTestExchange exchange)
    {
        Sites.Use();
        await _server.HandleAsync(exchange.Context).ConfigureAwait(false);
    }

    private async Task SignInArrivedAsync(CancellationToken cancellationToken)
    {
        await _signingIn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (_accounts is not null && _arriving.TryDequeue(out WebTestPerson? person))
            {
                try
                {
                    await (person.IsProgram ? _accounts.GiveKeyAsync(person, cancellationToken) : _accounts.SignInAsync(person, cancellationToken)).ConfigureAwait(false);
                }
                catch (System.Data.Common.DbException problem)
                {
                    ProgramStop.Stop(StopKind.WebTestStopped, person.Location, "the person of this test could not be kept in the test database: " + problem.Message);
                }
            }
        }
        finally
        {
            _signingIn.Release();
        }
    }

    private async Task WorkIsDoneAsync(CancellationToken cancellationToken)
    {
        if (_accounts is null)
        {
            return;
        }

        long started = _settings.Clock.GetTimestamp();
        while (!_accounts.Door.IsIdle && _settings.Clock.GetElapsedTime(started) < s_quietLimit)
        {
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }
    }
}
