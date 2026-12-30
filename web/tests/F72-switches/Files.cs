using System.Collections.Concurrent;
using AgniWatch;
using AgniWatch.Switches;

namespace AgniWeb.Tests.Switches;

internal sealed class Files(string log = "logs") : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("agni-switch-").FullName;

    public string Path => System.IO.Path.Combine(Root, log, "switches", "switches.json");

    public SwitchFile File => new(Root, log);

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

internal sealed class KeptLog : IEventLog
{
    public ConcurrentQueue<Happening> Events { get; } = new();

    public bool CanWrite => true;

    public void Write(Happening happening) => Events.Enqueue(happening);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
