using System.Net;
using System.Security.Cryptography;
using Agni.TestRunner;
using Agni.Web.Access;

namespace Agni.Web.Tests.Access;

internal sealed class LoginFixture : IDisposable
{
    internal const string Account = "a|b@example.com";
    internal const string Password = "correct horse battery";
    internal static readonly IPAddress Network = IPAddress.Parse("192.0.2.1");
    private readonly byte[] _master = RandomNumberGenerator.GetBytes(32);

    internal LoginFixture()
    {
        Login = NewLogin();
    }

    internal LoginClock Clock { get; } = new();

    internal MemoryAccessStore Store { get; } = new();

    internal AccessLogin Login { get; }

    internal AccessLogin NewLogin(Func<string, bool>? common = null) => new(Store, Clock, _master, common);

    internal AccessLogin NewLogin(Action<AccessChange> onChange) => new(Store, Clock, _master, onChange: onChange);

    internal AccessLogin NewLogin(IAccessStore store) => new(store, Clock, _master);

    internal ValueTask<AccessResult> TryPassword(string password, string network, CancellationToken cancellationToken,
        string account = Account, AccessLogin? login = null) =>
        (login ?? Login).CheckPasswordAsync(account, password, IPAddress.Parse(network), cancellationToken);

    internal async Task<AccountEnrollment> Enroll(CancellationToken cancellationToken)
    {
        AccountEnrollment? result = await Login.EnrollAsync(Account, Password, cancellationToken).ConfigureAwait(false);
        return result ?? throw new InvalidOperationException("Enrollment failed.");
    }

    internal async Task<string[]> Start(CancellationToken cancellationToken, string password = Password)
    {
        var result = await Login.CheckPasswordAsync(Account, password, Network, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, result.Status);
        return [AccessCookies.ChallengeName + "=" + result.Value];
    }

    internal async Task<string[]> SignIn(string code, CancellationToken cancellationToken)
    {
        var challenge = await Start(cancellationToken).ConfigureAwait(false);
        var result = await Login.CompleteSignInAsync(challenge, code, cancellationToken).ConfigureAwait(false);
        Check.Equal(AccessStatus.Accepted, result.Status);
        return [AccessCookies.SessionName + "=" + result.Value];
    }

    internal ValueTask<T> Peek<T>(Func<IAccessTransaction, CancellationToken, ValueTask<T>> read, CancellationToken cancellationToken) =>
        ((IAccessStore)Store).ExecuteAsync(Clock, (transaction, _, token) => read(transaction, token), cancellationToken);

    public void Dispose() => Store.Dispose();
}
