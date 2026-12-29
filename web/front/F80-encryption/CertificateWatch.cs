using System.Globalization;
using System.Net.Security;
using AgniWatch;

namespace AgniWeb.Front;

internal enum CertificateEvent
{
    Loaded,
    Refused,
    Restored,
    Expiring,
    Expired,
}

internal sealed record CertificateNotice(CertificateEvent Kind, int DaysLeft, string Message)
{
    internal EventKind Event => Kind switch
    {
        CertificateEvent.Refused => Events.CertificateRefused,
        CertificateEvent.Loaded when DaysLeft > 14 => Events.CertificateRenewed,
        CertificateEvent.Loaded or CertificateEvent.Restored => Events.CertificateUsable,
        CertificateEvent.Expiring or CertificateEvent.Expired => Events.CertificateRenewal,
        _ => throw new InvalidOperationException(),
    };
}

internal sealed class CertificateWatch(CertificateFiles files, string siteName, TimeProvider time, Func<CertificateNotice, CancellationToken, Task> tellAsync) : IAsyncDisposable
{
    private const string NoCertificate = "The HTTPS certificate could not be used. Install a valid certificate for the website in the private certificate folder.";
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim refresh = new(1);
    private CertificateLoad? active;
    private bool refused;
    private int lastWarning = int.MaxValue;
    private Task? watching;

    public CertificateWatch(CertificateFiles files, string siteName, TimeProvider time, Action<CertificateNotice> tell)
        : this(files, siteName, time, (notice, _) =>
        {
            tell(notice);
            return Task.CompletedTask;
        })
    {
    }

    public SslStreamCertificateContext? Current
    {
        get
        {
            CertificateLoad? loaded = Volatile.Read(ref active);
            DateTimeOffset now = time.GetUtcNow();
            return loaded is not null && loaded.Starts <= now && now < loaded.Ends ? loaded.Context : null;
        }
    }

    public int? DaysLeft => Volatile.Read(ref active) is { } loaded ? Days(loaded.Ends, time.GetUtcNow()) : null;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        if (Current is null)
        {
            throw new IOException(NoCertificate);
        }

        watching = WatchAsync(stop.Token);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReplaceAsync(cancellationToken).ConfigureAwait(false);
            if (Warning() is { } warning)
            {
                await tellAsync(warning, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            refresh.Release();
        }
    }

    private async Task ReplaceAsync(CancellationToken cancellationToken)
    {
        CertificateLoad? next;
        try
        {
            next = await files.ReadAsync(active?.Fingerprint, siteName, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            if (!refused)
            {
                refused = true;
                string message = Current is null ? NoCertificate
                    : "The new HTTPS certificate was refused. The previous certificate stays in use. Check the new certificate and file permissions.";
                await tellAsync(new(CertificateEvent.Refused, DaysLeft ?? 0, message), cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (next is not null)
        {
            if (active?.Context.TargetCertificate.Thumbprint != next.Context.TargetCertificate.Thumbprint || active.Ends != next.Ends)
            {
                lastWarning = int.MaxValue;
            }

            Volatile.Write(ref active, next);
            await tellAsync(new(CertificateEvent.Loaded, DaysLeft ?? 0, "The website loaded its HTTPS certificate."), cancellationToken).ConfigureAwait(false);
        }
        else if (refused)
        {
            if (Current is null)
            {
                return;
            }

            await tellAsync(new(CertificateEvent.Restored, DaysLeft ?? 0, "The HTTPS certificate files can be read again."), cancellationToken).ConfigureAwait(false);
        }

        refused = false;
    }

    private CertificateNotice? Warning()
    {
        if (DaysLeft is not int days)
        {
            return null;
        }

        int warning = days switch
        {
            <= 1 => days,
            <= 3 => 3,
            <= 7 => 7,
            <= 14 => 14,
            _ => int.MaxValue,
        };
        if (warning >= lastWarning)
        {
            return null;
        }

        lastWarning = warning;
        string unit = days == 1 ? "day" : "days";
        string message = days <= 0 ? "The HTTPS certificate has expired. Replace it to accept HTTPS connections."
            : string.Create(CultureInfo.InvariantCulture, $"The HTTPS certificate has {days} {unit} left. Replace it before it expires.");
        return new(days <= 0 ? CertificateEvent.Expired : CertificateEvent.Expiring, days, message);
    }

    private static int Days(DateTimeOffset end, DateTimeOffset now) => (int)Math.Ceiling((end - now).TotalDays);

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMinutes(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        try
        {
            if (watching is not null)
            {
                await watching.ConfigureAwait(false);
            }
        }
        finally
        {
            Volatile.Write(ref active, null);
            stop.Dispose();
            refresh.Dispose();
        }
    }
}
