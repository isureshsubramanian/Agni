using AgniWatch;
using AgniWatch.Alarms;
using AgniWatch.Dotnet;
using AgniWatch.Live;
using AgniWeb.Tests.Alarms;

namespace AgniWeb.Tests.Unknown;

internal sealed class Scene : IAsyncDisposable
{
    private readonly CancellationToken cancellationToken;
    private AlarmWatch? watch;
    private FileStream? only;
    private readonly List<(long At, long Requests)> told = [];

    public Scene(CancellationToken cancellationToken)
    {
        this.cancellationToken = cancellationToken;
        Started = Place.Clock.GetUtcNow();
        Open();
    }

    public AlarmTests.Place Place { get; } = new();

    public AlarmTests.Screen Screen { get; } = new();

    public DateTimeOffset Started { get; set; }

    public bool Alive { get; set; } = true;

    public bool Broken { get; set; }

    public bool Healthy { get; set; } = true;

    public bool Visited { get; set; }

    public bool Fine { get; set; }

    public bool OldDotnet { get; set; }

    public long Requests { get; set; }

    public void Guess(long times) => Place.Add(Events.NotSignedIn, 401, times);

    public void Tell(bool stopped = false)
    {
        LiveCount count = LiveCount.None with { Requests = Requests, Judged = Requests };
        long now = Place.Clock.GetTimestamp();
        told.Add((now, Requests));
        long before = told.Where(one => one.At <= now - 60).Select(static one => one.Requests).LastOrDefault();
        LiveCount minute = LiveCount.None with { Requests = Requests - before, Judged = Requests - before };
        LiveStep[] steps = [new(LiveStep.OwnVisit, Visited ? 2 : 1, 1, 1, 1)];
        new LiveFolder(Place.Folder).Write(new LiveState(Place.Clock.GetUtcNow(), Started, "one", stopped, Healthy, new LiveTarget(100, 99),
            minute, count, count, [], steps, [], Dotnet: "11.0.1", SwitchesRead: Fine ? true : null, LogRoom: Fine ? true : null));
    }

    public async Task LookAsync(int times, long seconds = 2, bool recordReply = false)
    {
        for (int look = 0; look < times; look++)
        {
            Place.Clock.Go(seconds);
            if (recordReply)
            {
                Place.Add(Events.Answered, 200);
            }

            if (Alive && !Broken)
            {
                Tell();
            }

            if (watch is not null)
            {
                await watch.PollAsync(cancellationToken);
            }
        }
    }

    public async Task SilentAsync(int times, long more = 1)
    {
        for (int look = 0; look < times; look++)
        {
            Requests += more;
            await LookAsync(1);
        }
    }

    public async Task GuessAsync(int times)
    {
        for (int look = 0; look < times; look++)
        {
            Guess(20);
            await LookAsync(1);
        }
    }

    public async Task DieAsync()
    {
        Alive = false;
        await LookAsync(8);
    }

    public void StopSite()
    {
        Alive = false;
        Place.Add(Events.Stopped);
        Tell(stopped: true);
    }

    public async Task StartSiteAsync()
    {
        Started = Place.Clock.GetUtcNow();
        Requests = 0;
        told.Clear();
        Broken = false;
        Alive = true;
        Healthy = true;
        Visited = false;
        Place.Add(Events.Started);
        await LookAsync(1);
    }

    public async Task StopAsync()
    {
        if (watch is not null)
        {
            await watch.DisposeAsync();
            watch = null;
        }

        only?.Dispose();
        only = null;
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        Open();
    }

    public async Task BreakAsync(string path, Action<string> harm, bool restart = false)
    {
        byte[] whole = await ReadAsync(path);
        bool alive = Alive;
        Alive = alive && path != Place.LiveFile;
        if (restart)
        {
            await StopAsync();
        }

        harm(path);
        if (restart)
        {
            Open();
        }

        await LookAsync(4);
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using (FileStream file = LogFile.CreatePrivate(path, new() { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.ReadWrite }))
        {
            file.Write(whole);
        }

        Alive = alive;
    }

    private async Task<byte[]> ReadAsync(string path)
    {
        await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] content = new byte[file.Length];
        await file.ReadExactlyAsync(content, cancellationToken);
        return content;
    }

    public async Task<(int Code, string Text)> CommandAsync(params string[] words) => (await CommandsAsync(words))[0];

    public async Task<(int Code, string Text)[]> CommandsAsync(params string[][] all)
    {
        Task<(int, string)[]> commands = Task.WhenAll(all.Select(words => Task.Run(() => RunAsync(words), cancellationToken)));
        while (!commands.IsCompleted)
        {
            await LookAsync(watch is null ? 0 : 1);
            await Task.Delay(5, cancellationToken);
        }

        return await commands;
    }

    private async Task<(int Code, string Text)> RunAsync(string[] words)
    {
        using StringWriter text = new();
        int code = await AgniWatch.Tool.Program.RunAsync([.. words, "--log", Place.Folder], text, text, Place.Clock, cancellationToken);
        return (code, text.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        Place.Dispose();
    }

    private void Open()
    {
        only = LogFile.OpenChecked(Path.Combine(Place.Folder, "watch.lock"), new() { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None });
        watch = new(Place.Folder, "watch", Screen, Place.Clock)
        {
            CheckRuntime = _ => Task.FromResult<RuntimeCheck?>(new(Started,
                new(OldDotnet ? DotnetStatus.UpdateNeeded : DotnetStatus.Safe, "11.0.1", Place.Clock.GetUtcNow(), null, null, [], false, false, ""))),
        };
    }
}
