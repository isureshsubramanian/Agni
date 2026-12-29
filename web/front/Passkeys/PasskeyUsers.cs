using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgniWeb.Front;

internal sealed class PasskeyUsers(IServiceProvider services, string? account, IList<UserPasskeyInfo> keys, CancellationToken cancellationToken)
    : UserManager<string>(new PasskeyStore(account, keys), new OptionsWrapper<IdentityOptions>(new()),
        new PasswordHasher<string>(), [], [], new UpperInvariantLookupNormalizer(), new IdentityErrorDescriber(),
        services, NullLogger<UserManager<string>>.Instance)
{
    protected override CancellationToken CancellationToken => cancellationToken;
}

internal sealed class PasskeyStore(string? account, IList<UserPasskeyInfo> keys) : IUserPasskeyStore<string>
{
    public Task<string?> FindByIdAsync(string userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(userId == account ? account : null);
    }

    public Task<string> GetUserIdAsync(string user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(user);
    }

    public Task<IList<UserPasskeyInfo>> GetPasskeysAsync(string user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IList<UserPasskeyInfo>>(user == account ? keys : []);
    }

    public Task<string?> FindByPasskeyIdAsync(byte[] credentialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Find(credentialId) is null ? null : account);
    }

    public Task<UserPasskeyInfo?> FindPasskeyAsync(string user, byte[] credentialId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(user == account ? Find(credentialId) : null);
    }

    private UserPasskeyInfo? Find(byte[] credentialId) =>
        keys.SingleOrDefault(key => key.CredentialId.AsSpan().SequenceEqual(credentialId));

    public void Dispose() { }

    public Task AddOrUpdatePasskeyAsync(string user, UserPasskeyInfo passkey, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task RemovePasskeyAsync(string user, byte[] credentialId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetUserNameAsync(string user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetUserNameAsync(string user, string? userName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetNormalizedUserNameAsync(string user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task SetNormalizedUserNameAsync(string user, string? normalizedName, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> CreateAsync(string user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> DeleteAsync(string user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IdentityResult> UpdateAsync(string user, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => throw new NotSupportedException();
}
