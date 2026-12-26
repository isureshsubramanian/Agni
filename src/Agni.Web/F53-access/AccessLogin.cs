using System.Collections.Immutable;

namespace Agni.Web.Access;

public sealed partial class AccessLogin
{
    private readonly IAccessStore _store;
    private readonly TimeProvider _clock;
    private readonly Func<string, bool> _isCommonPassword;
    private readonly Action<AccessChange>? _onChange;
    private readonly SecretStorage _secrets;
    private readonly CookieProtection _cookies;
    private readonly PuzzleMaker _puzzles;
    private readonly KnownBrowsers _browsers;
    private long _failedChangeReports;

    public AccessLogin(IAccessStore store, TimeProvider clock, ReadOnlySpan<byte> masterKey,
        Func<string, bool>? isCommonPassword = null, Action<AccessChange>? onChange = null)
    {
        _store = store;
        _clock = clock;
        _isCommonPassword = isCommonPassword ?? CommonPasswords.Contains;
        _onChange = onChange;
        _secrets = new SecretStorage(masterKey);
        _cookies = new CookieProtection(_secrets);
        _puzzles = new PuzzleMaker(_secrets.Derive("sign-in puzzle"));
        _browsers = new KnownBrowsers(_secrets.Derive("known browser"));
    }

    public long FailedChangeReports => Interlocked.Read(ref _failedChangeReports);

    internal TimeProvider Clock => _clock;

    internal PuzzleLevels Puzzles { get; init; } = PuzzleLevels.Product;

    public async ValueTask<AccountEnrollment?> EnrollAsync(
        string account, string password, CancellationToken cancellationToken)
    {
        string? name = AccountName(account);
        if (name is null || !GoodPassword(password))
            return null;

        var (entered, hash) = await PasswordWork.RunAsync(PasswordOwner.Person(name), () => AccessPasswords.Hash(password), cancellationToken).ConfigureAwait(false);
        if (!entered || hash is null)
            return null;

        ImmutableArray<string> recovery = CreateRecoveryCodes();
        return await InStore(async (transaction, now, token) =>
        {
            if (await transaction.FindPersonAsync(name, forUpdate: true, token).ConfigureAwait(false) is not null)
                return null;

            Guid id = Guid.NewGuid();
            string secret = CreatePhoneSecret(id, out string sealedPhone);
            long number = await transaction.AddPersonAsync(new AccessAccount(0, id, name, hash, sealedPhone, -1,
                Guid.NewGuid(), Guid.NewGuid()), token).ConfigureAwait(false);
            await transaction.ReplaceRecoveryCodesAsync(number, HashRecoveryCodes(recovery), token).ConfigureAwait(false);
            return new AccountEnrollment(id, number, secret, recovery);
        }, cancellationToken).ConfigureAwait(false);
    }

    private bool GoodPassword(string password) =>
        AccessPasswords.Fits(password, minimum: 8) && !_isCommonPassword(password);

    internal static string? AccountName(string? account) =>
        account is { Length: > 0 and <= 320 } && !string.IsNullOrWhiteSpace(account) && StoresExactly(account.Trim())
            ? account.Trim().ToLowerInvariant()
            : null;

    private static bool StoresExactly(string name)
    {
        foreach (System.Text.Rune rune in name.EnumerateRunes())
        {
            if (rune == System.Text.Rune.ReplacementChar || System.Text.Rune.IsControl(rune))
                return false;
        }

        return true;
    }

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

    private ValueTask<T> InStore<T>(Func<IAccessTransaction, DateTimeOffset, CancellationToken, ValueTask<T>> operation,
        CancellationToken cancellationToken) =>
        _store.ExecuteAsync(_clock, operation, cancellationToken);
}
