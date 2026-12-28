using System.Collections.Concurrent;
using System.Net.Sockets;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class Door(IEventLog log, int mostUnknown) : IDisposable
{
    private const int LongestQueue = 128;

    private static readonly TimeSpan LongestGreeting = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PauseAfterProblem = TimeSpan.FromSeconds(1);

    private readonly Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly ConcurrentDictionary<Copy, bool> expected = new();
    private readonly SemaphoreSlim places = new(mostUnknown, mostUnknown);
    private uint ourUser;

    public async Task OpenAsync(string place, CancellationToken cancellationToken)
    {
        UnixDomainSocketEndPoint end = new(place);
        socket.Bind(end);
        socket.Listen(LongestQueue);
        if (Peer.CanTell)
        {
            using Socket self = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await self.ConnectAsync(end, cancellationToken).ConfigureAwait(false);
            using Socket seen = await socket.AcceptAsync(cancellationToken).ConfigureAwait(false);
            Peer us = Peer.Of(seen);
            if (us.Process != Environment.ProcessId)
            {
                throw new IOException("The private connection does not tell who is on the other side.");
            }

            ourUser = us.User;
        }
    }

    public void Expect(Copy copy) => expected[copy] = true;

    public void Forget(Copy copy) => expected.TryRemove(copy, out _);

    public async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                Greet(await socket.AcceptAsync(cancellationToken).ConfigureAwait(false), cancellationToken);
            }
            catch (SocketException problem)
            {
                log.Write(new Happening(Events.ProgramFailed) { Detail = $"the private connection could not accept: {problem.SocketErrorCode}" });
                await Task.Delay(PauseAfterProblem, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose() => socket.Dispose();

    private void Greet(Socket other, CancellationToken cancellationToken)
    {
        if (!places.Wait(0, CancellationToken.None))
        {
            other.Dispose();
            Refuse("too many unknown connections at once");
            return;
        }

        _ = GreetAsync(other, cancellationToken);
    }

    private async Task GreetAsync(Socket other, CancellationToken cancellationToken)
    {
        NetworkStream stream = new(other, ownsSocket: true);
        string? wrong = "the connection failed";
        try
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(LongestGreeting);
            wrong = await JudgeAsync(stream, limit.Token).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or SocketException or InvalidDataException)
        {
            wrong = "it went away or said no word of the right size";
        }
        catch (OperationCanceledException)
        {
            wrong = cancellationToken.IsCancellationRequested ? "the website stops" : "it did not say its word in time";
        }
        finally
        {
            places.Release();
            if (wrong is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (wrong is not null && !cancellationToken.IsCancellationRequested)
        {
            Refuse(wrong);
        }
    }

    private async Task<string?> JudgeAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        Peer? peer = Peer.CanTell ? Peer.Of(stream.Socket) : null;
        if (peer is { } other && other.User != ourUser)
        {
            return "it belongs to another user";
        }

        byte[] said = await Frame.ReadAsync(stream, Copy.WordBytes, cancellationToken).ConfigureAwait(false);
        if (Find(said) is not { } copy)
        {
            return "it said a wrong or used word";
        }

        if (peer is { } known && known.Process != await copy.Number.WaitAsync(cancellationToken).ConfigureAwait(false))
        {
            return "it said the word of another process";
        }

        return expected.TryRemove(copy, out _) && copy.TryConnect(stream) ? null : "it said a used word";
    }

    private Copy? Find(ReadOnlySpan<byte> said)
    {
        Copy? found = null;
        foreach (Copy copy in expected.Keys)
        {
            if (copy.HasWord(said))
            {
                found = copy;
            }
        }

        return found;
    }

    private void Refuse(string reason) => log.Write(new Happening(Events.CopyRefused) { Detail = reason });
}
