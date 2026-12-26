using System.Security.Cryptography;
using Agni.Runtime;
using Agni.Web.Access;

namespace Agni.Web;

internal sealed class WebTestAccounts : IAsyncDisposable
{
    private static readonly TimeSpan s_notFresh = TimeSpan.FromMinutes(10);

    private readonly MemoryAccessStore _store;
    private readonly CookieProtection _cookies;
    private readonly TimeProvider _clock;

    public WebTestAccounts(WebAccountsText accounts, AccountMessageRoute sender, WebTestSites sites, WebServerSettings used, AgniDatabase? database, IReadOnlyList<WebRoute> routes)
    {
        _clock = used.Clock;
        _store = new MemoryAccessStore { KeepPerson = database is null ? null : (person, token) => KeepAsync(database, person, token) };
        byte[] key = RandomNumberGenerator.GetBytes(32);
        _cookies = new CookieProtection(new SecretStorage(key));
        var work = new AccountWork((message, token) => SendAsync(sender, sites, message, token), used.Log, used.Clock);
        var login = new AccessLogin(_store, used.Clock, key, onChange: change => work.Post(AccountMessageTexts.Changed(change)));
        Door = new AccountDoor(login, accounts, work, null, AccountDoor.Rights(routes, used.Files));
    }

    public AccountDoor Door { get; }

    public async Task GiveKeyAsync(WebTestPerson program, CancellationToken cancellationToken)
    {
        string secret = AccessTokens.Create();
        IAccessStore store = _store;
        await store.ExecuteAsync(_clock, async (transaction, now, token) =>
        {
            AccessAccount owner = await transaction.FindPersonAsync(program.Name, forUpdate: true, token).ConfigureAwait(false)
                ?? await AddAsync(transaction, program.Name, token).ConfigureAwait(false);
            var key = new ProgramKeyEntry(Guid.NewGuid(), owner.Number, "test", now, now.AddDays(1), [.. program.Roles.Distinct(StringComparer.Ordinal)]);
            await transaction.AddProgramKeyAsync(AccessTokens.Digest(secret)!, key, token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        program.Visitor.Key = secret;
    }

    public async Task<long> SignInAsync(WebTestPerson signed, CancellationToken cancellationToken)
    {
        IAccessStore store = _store;
        (string value, long number) = await store.ExecuteAsync(_clock, async (transaction, now, token) =>
        {
            AccessAccount person = await transaction.FindPersonAsync(signed.Name, forUpdate: true, token).ConfigureAwait(false)
                ?? await AddAsync(transaction, signed.Name, token).ConfigureAwait(false);
            foreach (string role in await transaction.ReadRolesAsync(person.Number, token).ConfigureAwait(false))
            {
                if (!signed.Roles.Contains(role, StringComparer.Ordinal))
                {
                    await transaction.RemoveRoleAsync(person.Number, role, token).ConfigureAwait(false);
                }
            }

            foreach (string role in signed.Roles)
            {
                await transaction.AddRoleAsync(person.Number, role, now, token).ConfigureAwait(false);
            }

            IssuedCookie cookie = await _cookies.CreateAsync(transaction, now, CookieProtection.Session, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The session of a test could not be made.");
            var session = new SessionEntry(cookie.Digest, person.Number, person.Id, signed.Fresh ? now : now - s_notFresh, now, null);
            await transaction.AddSessionAsync(session, AccessLogin.SessionExpiry(session), token).ConfigureAwait(false);
            return (cookie.Value, person.Number);
        }, cancellationToken).ConfigureAwait(false);
        signed.Visitor.Keep(AccessCookies.SessionName, value);
        return number;
    }

    public async ValueTask DisposeAsync()
    {
        await Door.DisposeAsync().ConfigureAwait(false);
        _store.Dispose();
    }

    private static async Task<AccessAccount> AddAsync(IAccessTransaction transaction, string name, CancellationToken cancellationToken)
    {
        long number = await transaction.AddPersonAsync(new AccessAccount(0, Guid.NewGuid(), name, string.Empty, string.Empty, -1, Guid.NewGuid(), Guid.NewGuid()), cancellationToken).ConfigureAwait(false);
        return await transaction.FindPersonAsync(number, forUpdate: true, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The person of a test could not be kept.");
    }

    private static async ValueTask<AccessAccount?> KeepAsync(AgniDatabase database, AccessAccount person, CancellationToken cancellationToken) =>
        await database.KeepTestPersonAsync(person.Name, person.Id.ToString("N"), cancellationToken).ConfigureAwait(false) is { } kept
            ? person with { Number = kept.Number, Id = Guid.TryParse(kept.Id, out Guid id) ? id : person.Id }
            : null;

    private static async Task<bool> SendAsync(AccountMessageRoute sender, WebTestSites sites, OutgoingMessage message, CancellationToken cancellationToken)
    {
        sites.Use();
        return await sender.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
