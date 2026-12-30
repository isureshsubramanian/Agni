using System.Security.Cryptography;
using Agni.TestRunner;
using AgniWeb.Front;

namespace AgniWeb.Tests.Encryption;

internal static partial class CertificateTests
{
    [Test]
    private static async Task The_watch_checks_every_minute_and_on_demand(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        TickClock clock = new();
        using RSA key = RSA.Create(2048);
        using var first = Make(key, Name, "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(40));
        using var second = Make(key, Name, "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(50));
        CertificateFiles files = await WriteAsync(folder.Place, first, key, "pem", cancellationToken);
        TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using CertificateWatch watch = new(files, Name, clock, notice =>
        {
            if (notice.Kind == CertificateEvent.Loaded && notice.DaysLeft == 50)
            {
                changed.TrySetResult();
            }
        });
        await watch.StartAsync(cancellationToken);
        Check.Equal(TimeSpan.FromMinutes(1), clock.Period);
        (string What, bool Tick, string Expected)[] rows =
        [
            ("before the next check", false, first.Thumbprint),
            ("at the next minute", true, second.Thumbprint),
        ];
        await WriteAsync(folder.Place, second, key, "pem", cancellationToken);
        foreach ((string what, bool tick, string expected) in rows)
        {
            if (tick)
            {
                clock.Tick();
                await changed.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            }

            Check.Equal(expected, watch.Current?.TargetCertificate.Thumbprint, what);
        }

        await WriteAsync(folder.Place, first, key, "pem", cancellationToken);
        await watch.RefreshAsync(cancellationToken);
        Check.Equal(first.Thumbprint, watch.Current?.TargetCertificate.Thumbprint, "an immediate reload does not wait for the next minute");
    }

    private sealed class TickClock : TimeProvider
    {
        private Action? tick;

        public DateTimeOffset Now { get; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public TimeSpan Period { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Period = period;
            Check.Equal(period, dueTime);
            tick = () => callback(state);
            return new FakeTimer();
        }

        public void Tick() => tick?.Invoke();
    }

    private sealed class FakeTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
