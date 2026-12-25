using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private readonly IAccessStore _store;
    private readonly TimeProvider _clock;
    private readonly Func<string, bool>? _isCommonPassword;
    private readonly Action<AccessChange>? _onChange;
    private readonly SecretStorage _secrets;
    private readonly CookieProtection _cookies;
    private long _failedChangeReports;

    public AccessLogin(IAccessStore store, TimeProvider clock, ReadOnlySpan<byte> masterKey,
        Func<string, bool>? isCommonPassword = null, Action<AccessChange>? onChange = null)
    {
        _store = store;
        _clock = clock;
        _isCommonPassword = isCommonPassword;
        _onChange = onChange;
        _secrets = new SecretStorage(masterKey);
        _cookies = new CookieProtection(_secrets);
    }

    public long FailedChangeReports => Interlocked.Read(ref _failedChangeReports);

    internal TimeProvider Clock => _clock;

    public async ValueTask<AccountEnrollment?> EnrollAsync(
        string account, string password, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null || !GoodPassword(password))
            return null;

        var (entered, hash) = await PasswordWork.RunAsync(() => AccessPasswords.Hash(password), cancellationToken).ConfigureAwait(false);
        if (!entered || hash is null)
            return null;

        return await InStore((transaction, _) =>
        {
            if (transaction.Read<AccessAccount>(name) is not null)
                return null;

            Guid id = Guid.NewGuid();
            string secret = CreatePhoneSecret(id, out string sealedPhone);
            ImmutableArray<string> recovery = CreateRecoveryCodes();
            transaction.Write(name, new AccessAccount(id, hash, sealedPhone, -1,
                Guid.NewGuid(), Guid.NewGuid(), HashRecoveryCodes(recovery), []));
            return new AccountEnrollment(id, secret, recovery);
        }, cancellationToken).ConfigureAwait(false);
    }

    private bool GoodPassword(string password) =>
        AccessPasswords.Fits(password, minimum: 8) && _isCommonPassword?.Invoke(password) != true;

    internal static string? AccountName(string? account) =>
        account is { Length: > 0 and <= 320 } && !string.IsNullOrWhiteSpace(account)
            ? account.Trim().ToLowerInvariant()
            : null;

    private AccessStatus Report(AccessChange? change)
    {
        if (change is null)
            return AccessStatus.Rejected;

        try
        {
            _onChange?.Invoke(change);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _failedChangeReports);
        }

        return AccessStatus.Accepted;
    }

    private ValueTask<T> InStore<T>(Func<IAccessTransaction, DateTimeOffset, T> operation, CancellationToken cancellationToken) =>
        _store.ExecuteAsync(_clock, operation, cancellationToken);
}
