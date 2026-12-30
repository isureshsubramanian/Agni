using AgniWatch;
using AgniWatch.Switches;

namespace AgniWeb.Front;

internal sealed class SwitchWatch(SwitchFile file, IEventLog log, Action<string> tell) : IAsyncDisposable
{
    private static readonly TimeSpan MomentOfReplacing = TimeSpan.FromMilliseconds(100);
    private readonly CancellationTokenSource stop = new();
    private SwitchEntry[] last = [];
    private bool damaged;
    private bool loaded;
    private SwitchState state = SwitchState.Clear;
    private Task? watching;

    public string Obeyed => Volatile.Read(ref last) is [.., { } newest] && !damaged ? newest.Id.ToString() : "";

    public bool IsRead => loaded && !damaged;

    public SwitchState Now => Volatile.Read(ref state);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
        watching = WatchAsync(stop.Token);
    }

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        SwitchEntry[] next;
        try
        {
            next = await ReadTwiceAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (!damaged)
            {
                damaged = true;
                Volatile.Write(ref state, new SwitchState(last, damaged: true, unknown: !loaded));
                string message = (loaded ? "The switch file could not be trusted. Changes are paused, and the last known switches stay. " : "The switch file could not be trusted. Changes are paused and no key is accepted, because nobody knows who was blocked. ") + SwitchFile.Repair;
                log.Write(new Happening(Events.SwitchFileUnsafe) { Detail = message });
                tell(message);
            }

            return;
        }

        bool first = !loaded;
        loaded = true;
        if (!damaged && next.SequenceEqual(last))
        {
            return;
        }

        SwitchEntry[] settings = SwitchEntry.Latest(next);
        Volatile.Write(ref state, new SwitchState(settings));
        if (damaged)
        {
            damaged = false;
            log.Write(new Happening(Events.SwitchFileRestored) { Detail = "The website can read the switches again." });
            tell("The website can read the switches again. Run agniweb switch to see the settings.");
        }

        foreach (SwitchEntry change in first ? settings.Where(static one => one.On) : next.Except(last))
        {
            log.Write(first ? new Happening(Events.SwitchChanged) { Detail = $"still set at the start, by {change.Who}: {change.Setting}: {change.Why}" }
                : new Happening(Events.SwitchChanged) { Who = change.Who, Detail = $"{change.Setting}: {change.Why}" });
        }

        foreach (SwitchEntry gone in SwitchEntry.Latest(last).Where(static one => one.On).Where(one => !settings.Any(found => found.Kind == one.Kind && found.Target == one.Target)))
        {
            log.Write(new Happening(Events.SwitchChanged) { Detail = $"{(gone with { On = false }).Setting}: saved switch was removed" });
        }

        last = next;
    }

    private async Task<SwitchEntry[]> ReadTwiceAsync(CancellationToken cancellationToken)
    {
        try
        {
            SwitchEntry[] found = await file.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (found.Length > 0 || last.Length == 0)
            {
                return found;
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException && !damaged)
        {
            await Task.Delay(MomentOfReplacing, cancellationToken).ConfigureAwait(false);
            return await file.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        await Task.Delay(MomentOfReplacing, cancellationToken).ConfigureAwait(false);
        return await file.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        stop.Dispose();
        if (watching is not null)
        {
            await watching.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
