using System.Net;
using Agni.Runtime;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Access;

internal sealed partial class AccountDoor : IAsyncDisposable
{
    public const long FirstNumber = 1_000_000_000;

    public const int PageSize = 50;

    public static readonly TimeSpan InvitationValid = TimeSpan.FromHours(72);

    private readonly AccessLogin _login;
    private readonly WebAccountsText _accounts;
    private readonly AccountWork _work;
    private readonly PasswordResetRequests _resets;
    private readonly IAsyncDisposable? _store;
    private readonly IReadOnlyList<string> _rights;
    private readonly Dictionary<long, AccountEndpoint> _endpoints = [];

    public AccountDoor(AccessLogin login, WebAccountsText accounts, AccountWork work, IAsyncDisposable? store, IReadOnlyList<string> rights)
    {
        _login = login;
        _accounts = accounts;
        _work = work;
        _store = store;
        _rights = rights;
        _resets = new PasswordResetRequests(login, (account, code, token) => work.SendAsync(AccountMessageTexts.ResetCode(account, code), token));
        Who = new AccountsWho(login, accounts);
        long number = FirstNumber;
        foreach (AccountEndpoint endpoint in Endpoints())
        {
            _endpoints[number] = endpoint;
            Routes.Add(new WebRoute(number++, endpoint.Method, endpoint.Address, endpoint.Access, Fresh: endpoint.Fresh, Limits: new RouteLimits(Body: 16_384)));
        }
    }

    public static IReadOnlyList<string> Addresses { get; } =
    [
        "/account/sign-in", "/account/sign-in/code", "/account/sign-out", "/account/sign-out-everywhere", "/account/me", "/account/password",
        "/account/reset/start", "/account/reset/finish", "/account/phone/start", "/account/phone/finish", "/account/phone/restart", "/account/recovery-codes",
        "/account/invitation/accept", "/account/sign-up", "/account/prove-again", "/account/people", "/account/people/invite",
        "/account/people/give-role", "/account/people/take-role", "/account/people/close", "/account/people/reopen", "/account/people/end-sessions",
        "/account/people/restart-phone",
        PuzzleScript.Address,
        "/account/keys", "/account/keys/make", "/account/keys/cancel",
    ];

    public static IReadOnlyList<string> Rights(IReadOnlyList<WebRoute> routes, IReadOnlyList<StaticFile> files) =>
        [.. routes.Select(static route => route.Access).Concat(files.Select(static file => file.Access)).SelectMany(static access => access?.Keys ?? [])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    internal bool IsIdle => _resets.IsIdle && _work.IsIdle;

    public IWhoIsAsking Who { get; }

    public List<WebRoute> Routes { get; } = [];

    public bool Owns(WebRoute route) => _endpoints.ContainsKey(route.Number) && route.Number >= FirstNumber;

    public async Task<WebAnswer> AnswerAsync(WebRoute route, HttpContext context, PersonSession? person, bool sameSite, IPAddress visitor,
        CancellationToken cancellationToken)
    {
        AccountEndpoint endpoint = _endpoints[route.Number];
        if (endpoint.Method != "GET" && !sameSite)
        {
            throw CrossSiteCheck.Refused();
        }

        AccountBody body = await AccountBody.ReadAsync(route, context, endpoint.Fields, cancellationToken).ConfigureAwait(false);
        PersonSession? still = person;
        if (!endpoint.Access.Public && endpoint.Method != "GET")
        {
            Asker asker = await AskerReader.FindAsync(context.Request, Who, cancellationToken).ConfigureAwait(false);
            AccessCheck.Check(route, asker, _login.Clock.GetUtcNow());
            still = asker.Person;
        }

        return await endpoint.Answer(new AccountCall(body, context, still, visitor, cancellationToken)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _resets.DisposeAsync().ConfigureAwait(false);
        await _work.DisposeAsync().ConfigureAwait(false);
        if (_store is not null)
        {
            await _store.DisposeAsync().ConfigureAwait(false);
        }
    }

    private IEnumerable<AccountEndpoint> Endpoints()
    {
        var everyone = new AccessRule(Public: true);
        var signedIn = new AccessRule(SignedIn: true);
        var manager = new AccessRule(Roles: [_accounts.Manager]);
        yield return new("POST", "/account/sign-in", everyone, false, ["email", "password", "puzzle", "solution"], SignInAsync);
        yield return new("GET", PuzzleScript.Address, everyone, false, [], PuzzleScriptAsync);
        yield return new("POST", "/account/sign-in/code", everyone, false, ["code"], SignInCodeAsync);
        yield return new("POST", "/account/sign-out", signedIn, false, [], SignOutAsync);
        yield return new("POST", "/account/sign-out-everywhere", signedIn, false, [], SignOutEverywhereAsync);
        yield return new("GET", "/account/me", signedIn, false, [], MeAsync);
        yield return new("POST", "/account/password", signedIn, false, ["password", "new_password"], PasswordAsync);
        yield return new("POST", "/account/reset/start", everyone, false, ["email"], ResetStartAsync);
        yield return new("POST", "/account/reset/finish", everyone, false, ["code", "password"], ResetFinishAsync);
        yield return new("POST", "/account/phone/start", signedIn, false, ["password", "code"], PhoneStartAsync);
        yield return new("POST", "/account/phone/finish", signedIn, false, ["code"], PhoneFinishAsync);
        yield return new("POST", "/account/recovery-codes", signedIn, false, ["password", "code"], RecoveryCodesAsync);
        yield return new("POST", "/account/invitation/accept", everyone, false, ["code", "password"], AcceptAsync);
        yield return new("POST", "/account/sign-up", everyone, false, ["email"], SignUpAsync);
        yield return new("POST", "/account/prove-again", signedIn, false, ["password", "code"], ProveAgainAsync);
        yield return new("GET", "/account/people", manager, true, [], PeopleAsync);
        yield return new("POST", "/account/people/invite", manager, true, ["email", "role"], InviteAsync);
        yield return new("POST", "/account/people/give-role", manager, true, ["person", "role"], call => RoleAsync(call, give: true));
        yield return new("POST", "/account/people/take-role", manager, true, ["person", "role"], call => RoleAsync(call, give: false));
        yield return new("POST", "/account/people/close", manager, true, ["person"], call => CloseAsync(call, close: true));
        yield return new("POST", "/account/people/reopen", manager, true, ["person"], call => CloseAsync(call, close: false));
        yield return new("POST", "/account/people/end-sessions", manager, true, ["person"], EndSessionsAsync);
        yield return new("POST", "/account/people/restart-phone", manager, true, ["person", "person_checked"], RestartPhoneAsync);
        yield return new("POST", "/account/phone/restart", everyone, false, ["code", "password"], PhoneRestartAsync);
        yield return new("GET", "/account/keys", manager, true, [], KeysAsync);
        yield return new("POST", "/account/keys/make", manager, true, ["person", "name", "rights", "days"], MakeKeyAsync);
        yield return new("POST", "/account/keys/cancel", manager, true, ["number"], CancelKeyAsync);
    }

    private static void SetSession(AccountCall call, string value)
    {
        call.Context.Response.Cookies.Append(AccessCookies.SessionName, value, AccessCookies.SessionOptions());
        call.Context.Response.Cookies.Delete(AccessCookies.ChallengeName, AccessCookies.ChallengeOptions());
    }

    private static void EndSession(AccountCall call) =>
        call.Context.Response.Cookies.Delete(AccessCookies.SessionName, AccessCookies.SessionOptions());

    private string Role(AccountCall call)
    {
        string role = call.Body.Text("role");
        return _accounts.Roles.Contains(role, StringComparer.Ordinal) ? role : throw AccountBody.Wrong("role", "is not a role of this program");
    }
}
