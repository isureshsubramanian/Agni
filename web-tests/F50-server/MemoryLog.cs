using System.Collections.Concurrent;

namespace Agni.Web.Tests.Server;

internal sealed class MemoryLog : IRequestLog
{
    private readonly ConcurrentQueue<string> _lines = new();

    public bool Broken { get; set; }

    public IReadOnlyList<string> Lines => [.. _lines];

    public void Write(RequestLogLine line) => Add(line.ToJson());

    public void Write(RefusedSummaryLine line) => Add(line.ToJson());

    public void Clear() => _lines.Clear();

    private void Add(string line)
    {
        if (Broken)
        {
            throw new IOException("The disk is full.");
        }

        _lines.Enqueue(line);
    }
}
