using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal sealed class ProgramRegistration : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopped = new();
    internal const string Prefix = "agni_program_";
    private readonly Guid number;
    private readonly ProgramPermissions permissions;
    private DateTimeOffset? issued;
    private Task? stopping;

    internal ProgramRegistration(ProgramPermissions permissions) : this(permissions, Guid.NewGuid()) { }

    private ProgramRegistration(ProgramPermissions permissions, Guid number)
    {
        this.permissions = permissions;
        this.number = number;
    }

    internal ProgramPermissions Permissions => permissions;
    internal DateTimeOffset? Issued
    {
        get
        {
            lock (gate)
            {
                return stopping is null ? issued : null;
            }
        }
    }

    internal static bool ValidId(string keyId) => keyId is { Length: 45 } && keyId.StartsWith(Prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(keyId.AsSpan(Prefix.Length), "N", out Guid value) && value != Guid.Empty
        && keyId == $"{Prefix}{value:N}";

    internal static ProgramRegistration? FromReview(ProgramPermissions permissions, HumanReview review)
    {
        string scope = permissions.ReviewId;
        if (review.For is null || review.For.Length != scope.Length + 33 || !review.For.StartsWith(scope, StringComparison.Ordinal)
            || review.For[scope.Length] != '-' || !Guid.TryParseExact(review.For.AsSpan(scope.Length + 1), "N", out Guid id)
            || id == Guid.Empty || !review.Matches($"{scope}-{id:N}", TimeProvider.System.GetUtcNow()))
        {
            return null;
        }

        return new(permissions, id);
    }

    internal static ProgramRegistration? Restore(ProgramPermissions permissions, string keyId,
        HumanReview review, CommandCatalog current, DateTimeOffset issued)
    {
        if (!ValidId(keyId))
        {
            return null;
        }

        Guid id = Guid.ParseExact(keyId.AsSpan(Prefix.Length), "N");
        if (!review.Matches($"{permissions.ReviewId}-{id:N}", issued) || issued >= permissions.Expires || !permissions.Matches(current))
        {
            return null;
        }

        return new(permissions, id) { issued = issued };
    }

    internal string ReviewId => $"{permissions.ReviewId}-{number:N}";
    internal string KeyId => $"{Prefix}{number:N}";

    internal string? Issue(HumanReview? review, CommandCatalog current, DateTimeOffset now)
    {
        lock (gate)
        {
            if (issued.HasValue || stopping is not null || now >= permissions.Expires
                || review?.Matches(ReviewId, now) != true || !permissions.Matches(current))
            {
                return null;
            }

            issued = now;
            return KeyId;
        }
    }

    internal bool NoticeDue(DateTimeOffset now, TimeSpan advance)
    {
        lock (gate)
        {
            return Active(now) && permissions.Expires - now <= advance;
        }
    }

    private bool Active(DateTimeOffset now) => issued <= now && stopping is null && now < permissions.Expires;

    internal CancellationTokenSource? LinkWork(ProgramIdentity caller, string keyId, string verifiedPublicKeyId,
        ProgramAction action, CommandCatalog current, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            return Active(now) && caller == permissions.Program
                && keyId == KeyId && verifiedPublicKeyId == permissions.PublicKeyId && permissions.Covers(action, current)
                ? CancellationTokenSource.CreateLinkedTokenSource(stopped.Token, cancellationToken)
                : null;
        }
    }

    internal async Task<bool> CancelAsync(ProgramIdentity program, string keyId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task ending;
        lock (gate)
        {
            if (!issued.HasValue || program != permissions.Program || keyId != KeyId)
            {
                return false;
            }

            ending = stopping ??= stopped.CancelAsync();
        }

        await ending.ConfigureAwait(false);
        return true;
    }

    internal void Stop()
    {
        lock (gate)
        {
            stopping ??= stopped.CancelAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task ending;
        lock (gate)
        {
            ending = stopping ??= stopped.CancelAsync();
        }

        try
        {
            await ending.ConfigureAwait(false);
        }
        finally
        {
            stopped.Dispose();
        }
    }
}
