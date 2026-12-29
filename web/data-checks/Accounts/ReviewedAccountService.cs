using System.Buffers.Text;
using System.Collections.Frozen;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ReviewedAccountService
{
    private static readonly AccountResult Denied = new(false);
    private readonly RowProvider provider;
    private readonly OpenDataConnectionAsync open;
    private readonly FrozenDictionary<string, string> commands;
    private readonly SessionTokens sessions;
    private readonly DatabaseSessionStore store;
    private readonly TimeProvider time;

    private ReviewedAccountService(RowProvider provider, OpenDataConnectionAsync open, TimeProvider time)
    {
        this.provider = provider;
        this.open = open;
        this.time = time;
        commands = Commands(provider);
        store = new DatabaseSessionStore(provider, open, time);
        sessions = new SessionTokens(store, TimeSpan.FromMinutes(30), TimeSpan.FromHours(8), time);
    }

    public AccountDelivery CreateSender(Uri endpoint, int maximumAttempts, int perMinute) =>
        new(provider, open, commands, endpoint, maximumAttempts, perMinute, time);

    public AccountDelivery CreateOperatorSender(Uri endpoint, int maximumAttempts, int perMinute,
        X509Certificate2 clientCertificate, X509Certificate2 serviceCertificate) =>
        new(provider, open, commands, endpoint, maximumAttempts, perMinute, time, clientCertificate, serviceCertificate);

    public static IReadOnlyDictionary<string, string> ProposedCommands(string engine) => Commands(Engine(engine));

    public static ReviewedAccountService? Open(string engine, IReadOnlyDictionary<string, string> reviewed, OpenDataConnectionAsync open)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(reviewed);
        ReviewedAccountService service = new(Engine(engine), open, TimeProvider.System);
        return reviewed.Count == service.commands.Count && reviewed.All(item =>
            service.commands.TryGetValue(item.Key, out string? text) && text == item.Value) ? service : null;
    }

    private static RowProvider Engine(string engine) =>
        Enum.TryParse(engine, out RowProvider selected) && Enum.IsDefined(selected) && selected.ToString() == engine
            ? selected : throw new ArgumentException("Unsupported account database.", nameof(engine));

    public async Task ServeOnceAsync(Stream input, Stream output, CancellationToken cancellationToken)
    {
        (ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(input, cancellationToken).ConfigureAwait(false);
        AccountResult result;
        try
        {
            AccountCall? call = content.Length <= 1024 * 1024 ? JsonSerializer.Deserialize(content.Span, AccountJson.Default.AccountCall) : null;
            result = call is null ? Denied : await DispatchAsync(call, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is DbException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = Denied;
        }

        await TaggedFrame.WriteAsync(output, tag, JsonSerializer.SerializeToUtf8Bytes(result, AccountJson.Default.AccountResult),
            cancellationToken).ConfigureAwait(false);
    }

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private DbCommand Prepare(DbConnection db, DbTransaction? tx, string name, params object[] args) =>
        DatabaseCommands.Prepare(db, tx, provider, commands[name], args);

    internal async Task<AccountResult> DispatchAsync(AccountCall call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (call.Operation)
        {
            case AccountOperation.Ready:
                return new(true) { Name = provider.ToString() };
            case AccountOperation.Invitation when call.Invitation is { Length: 32 } invitation:
                return await LookupAsync(null, invitation, cancellationToken).ConfigureAwait(false);
            case AccountOperation.Credential when call.Credential is { Length: > 0 and <= 1364 } id:
                return await LookupAsync(id, null, cancellationToken).ConfigureAwait(false);
            case AccountOperation.Enroll when call.Invitation is { Length: 32 }:
            case AccountOperation.SignIn:
            case AccountOperation.AddDevice:
            case AccountOperation.RemoveDevice when call.Device > 0:
                return await SaveAsync(call, false, cancellationToken).ConfigureAwait(false);
            case AccountOperation.SignOut:
                return new(await sessions.EndAsync(call.Token, cancellationToken).ConfigureAwait(false));
            case AccountOperation.CheckActive when call.Fingerprint is { Length: 32 } fingerprint:
                return await CheckActiveAsync(fingerprint, cancellationToken).ConfigureAwait(false);
            case AccountOperation.Find:
            case AccountOperation.EndAll:
            case AccountOperation.Devices:
            case AccountOperation.Sessions:
            case AccountOperation.EndOther when call.Selection is { Length: 43 }:
                return await CurrentAsync(call, cancellationToken).ConfigureAwait(false);
            default:
                return Denied;
        }
    }

    private async Task<AccountResult> CheckActiveAsync(byte[] fingerprint, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbCommand check = Prepare(db, null, "check-active", fingerprint, time.GetUtcNow().ToUnixTimeMilliseconds());
        await using DbDataReader reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Denied;
        }

        long person = await reader.GetFieldValueAsync<long>(0, cancellationToken).ConfigureAwait(false);
        string name = await reader.GetFieldValueAsync<string>(1, cancellationToken).ConfigureAwait(false);
        return person > 0 && !await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new(true) { Person = person, Name = name } : Denied;
    }

    private async Task<AccountResult> CurrentAsync(AccountCall call, CancellationToken cancellationToken)
    {
        if (await sessions.FindAsync(call.Token, cancellationToken).ConfigureAwait(false) is not { } info
            || !long.TryParse(info.Person, NumberStyles.None, CultureInfo.InvariantCulture, out long person) || person <= 0)
        {
            return Denied;
        }

        if (call.Operation == AccountOperation.EndAll)
        {
            await sessions.EndAllOfPersonAsync(info.Person, cancellationToken).ConfigureAwait(false);
            return new(true);
        }

        if (call.Operation is AccountOperation.Sessions or AccountOperation.EndOther)
        {
            var rows = await sessions.ListOfPersonAsync(info.Person, cancellationToken).ConfigureAwait(false);
            string? Selection(SessionInfo row) => row.Fingerprint.AsSpan().SequenceEqual(info.Fingerprint)
                ? null : Base64Url.EncodeToString(HMACSHA256.HashData(info.Fingerprint, row.Fingerprint));
            if (call.Operation == AccountOperation.Sessions)
            {
                SessionView[] views = [.. rows.Select(row =>
                {
                    string? handle = Selection(row);
                    return new SessionView(row.CreatedAt.ToUnixTimeMilliseconds(), handle is null, handle);
                })];
                return views.Count(static row => row.Current) == 1 ? new(true) { Sessions = views } : Denied;
            }

            if (rows.SingleOrDefault(row => Selection(row) == call.Selection) is not { } target)
            {
                return Denied;
            }

            await using DbConnection connection = await open(null, cancellationToken).ConfigureAwait(false);
            await using DbCommand end = Prepare(connection, null, "end-other", person, target.Fingerprint,
                info.Fingerprint, time.GetUtcNow().ToUnixTimeMilliseconds());
            return await end.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1
                ? new(true) { Ended = target.Fingerprint } : Denied;
        }

        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        if (call.Operation == AccountOperation.Devices)
        {
            await using DbCommand mode = Prepare(db, null, "mode", person);
            if (await mode.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long required || required is not (0 or 1))
            {
                return Denied;
            }

            await using DbCommand devices = Prepare(db, null, "devices", person);
            await using DbDataReader reader = await devices.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            List<long> numbers = [];
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                numbers.Add(await reader.GetFieldValueAsync<long>(0, cancellationToken).ConfigureAwait(false));
            }

            return new(true) { Numbers = [.. numbers], NeedsTwo = required == 1 };
        }

        await using DbCommand name = Prepare(db, null, "account", person);
        return await name.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string value
            ? new(true) { Person = person, Name = value } : Denied;
    }

    private async Task<AccountResult> LookupAsync(string? credential, byte[]? invitation, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        await using DbCommand find = credential is null
            ? Prepare(db, null, "invitation", invitation!, now - 900000, now)
            : Prepare(db, null, "credential", Digest(credential));
        await using DbDataReader reader = await find.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Denied;
        }

        long person = await reader.GetFieldValueAsync<long>(0, cancellationToken).ConfigureAwait(false);
        string name = await reader.GetFieldValueAsync<string>(1, cancellationToken).ConfigureAwait(false);
        long required = await reader.GetFieldValueAsync<long>(2, cancellationToken).ConfigureAwait(false);
        StoredPasskey? key = credential is null ? null : new(person, credential,
            await reader.GetFieldValueAsync<string>(3, cancellationToken).ConfigureAwait(false));
        return person <= 0 || required is not (0 or 1) || await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? Denied : new(true) { Person = person, Name = name, Key = key, NeedsTwo = required == 1 };
    }

    internal async Task<bool> ConfirmApprovalAsync(AccountCall call, CancellationToken cancellationToken) =>
        call.Operation == AccountOperation.SignIn && (await SaveAsync(call, true, cancellationToken).ConfigureAwait(false)).Success;

    private async Task<AccountResult> SaveAsync(AccountCall call, bool approvalOnly, CancellationToken cancellationToken)
    {
        if (call.Verified is not { Person: > 0 } key || key.Restore() is null)
        {
            return Denied;
        }

        long person = key.Person;
        bool enroll = call.Operation == AccountOperation.Enroll;
        bool signIn = call.Operation == AccountOperation.SignIn;
        StoredPasskey? confirmation = call.Operation == AccountOperation.AddDevice ? call.Confirmation : key;
        if (!enroll && (call.Previous is not { } previous || previous.Person != person || previous.Restore() is null
            || confirmation is null || confirmation.Person != person || confirmation.CredentialId != previous.CredentialId
            || confirmation.Restore() is null))
        {
            return Denied;
        }

        if (!enroll && !signIn && call.Token is not { Length: 43 })
        {
            return Denied;
        }

        if (call.Partner is { } partner && ((!signIn && !enroll) || partner.Person != person
            || partner.CredentialId == key.CredentialId || partner.Restore() is null
            || signIn && (call.PartnerPrevious is not { } old || old.Person != person
                || old.CredentialId != partner.CredentialId || old.Restore() is null)))
        {
            return Denied;
        }

        NewSession? issued = signIn && !approvalOnly ? sessions.Issue(person.ToString(CultureInfo.InvariantCulture)) : null;
        return await CommitAsync(call, key, confirmation, issued, approvalOnly, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AccountResult> CommitAsync(AccountCall call, StoredPasskey key, StoredPasskey? confirmation, NewSession? issued, bool approvalOnly,
        CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        if (issued is not null)
        {
            await store.PruneAsync(db, cancellationToken).ConfigureAwait(false);
        }

        string? browser = null;
        await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        long person = key.Person;
        async Task<bool> ApplyAsync(string command, object[] values, CancellationToken stop)
        {
            await using DbCommand statement = Prepare(db, tx, command, values);
            return await statement.ExecuteNonQueryAsync(stop).ConfigureAwait(false) == 1;
        }

        await using (DbCommand locked = Prepare(db, tx, "session-lock", person))
        {
            if (await locked.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long owner || owner != person)
            {
                return Denied;
            }
        }

        bool paired = call.Partner is not null;
        await using (DbCommand mode = Prepare(db, tx, "mode", person))
        {
            if (await mode.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long required || required != (paired ? 1L : 0L))
            {
                return Denied;
            }
        }

        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        if (call.Operation is AccountOperation.AddDevice or AccountOperation.RemoveDevice)
        {
            await using DbCommand current = Prepare(db, tx, "active", person, Digest(call.Token!), now);
            if (await current.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long)
            {
                return Denied;
            }
        }

        if (call.Operation == AccountOperation.Enroll)
        {
            if (!await ApplyAsync("consume", [person, call.Invitation!, now - 900000, now], cancellationToken).ConfigureAwait(false))
            {
                return Denied;
            }
        }
        else if (confirmation is null || !await ApplyAsync("verify", [confirmation.Data, Digest(confirmation.Data), person,
            Digest(confirmation.CredentialId), Digest(call.Previous!.Data)], cancellationToken).ConfigureAwait(false))
        {
            return Denied;
        }

        if (issued is not null || approvalOnly)
        {
            if (call.Partner is { } other)
            {
                await using DbCommand pair = Prepare(db, tx, "pair", person, Digest(key.CredentialId), Digest(other.CredentialId));
                if (await pair.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not long
                    || !await ApplyAsync("verify", [other.Data, Digest(other.Data), person, Digest(other.CredentialId),
                        Digest(call.PartnerPrevious!.Data)], cancellationToken).ConfigureAwait(false))
                {
                    return Denied;
                }
            }

            if (issued is not null)
            {
                browser = await RememberAsync(db, tx, person, call.Browser, now, cancellationToken).ConfigureAwait(false);
                await store.PutLockedAsync(db, tx, issued.Info, paired, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            if (call.Partner is { } first
                && (!await ApplyAsync("register", [person, Digest(first.CredentialId), first.Data, Digest(first.Data)], cancellationToken).ConfigureAwait(false)
                    || !await ApplyAsync("notice", [Guid.NewGuid().ToString("N"), person, now, "device-added"], cancellationToken).ConfigureAwait(false)))
            {
                return Denied;
            }

            bool remove = call.Operation == AccountOperation.RemoveDevice;
            if (remove ? !await ApplyAsync("remove", [person, call.Device], cancellationToken).ConfigureAwait(false)
                : !await ApplyAsync("register", [person, Digest(key.CredentialId), key.Data, Digest(key.Data)], cancellationToken).ConfigureAwait(false))
            {
                return Denied;
            }

            if (!await ApplyAsync("notice", [Guid.NewGuid().ToString("N"), person, now, remove ? "device-removed" : "device-added"], cancellationToken).ConfigureAwait(false))
            {
                return Denied;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new(true) { Person = person, Token = issued?.Token, Browser = browser };
    }
}
