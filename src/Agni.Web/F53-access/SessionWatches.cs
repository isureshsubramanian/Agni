using System.Collections.Concurrent;

namespace Agni.Web.Access;

internal sealed class SessionWatches
{
    private readonly ConcurrentDictionary<string, Lazy<CancellationTokenSource>> _sources = new(StringComparer.Ordinal);

    internal int Count => _sources.Count;

    internal CancellationToken Watch(string digest) =>
        _sources.GetOrAdd(digest, static _ => new Lazy<CancellationTokenSource>(static () => new CancellationTokenSource())).Value.Token;

    internal void End(string digest)
    {
        if (_sources.TryRemove(digest, out Lazy<CancellationTokenSource>? source))
            AccessCancellation.Signal(source.Value);
    }

    internal void EndAll(IEnumerable<string> digests)
    {
        foreach (string digest in digests)
            End(digest);
    }

    internal string[] Watched() => [.. _sources.Keys];
}
