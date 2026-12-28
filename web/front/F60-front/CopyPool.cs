using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using AgniWatch;

namespace AgniWeb.Front;

internal sealed class CopyPool : IAsyncDisposable
{
    private const int WordBytes = 32;

    private readonly StartOrder order;
    private readonly IEventLog log;
    private readonly string folder = Directory.CreateTempSubdirectory("agniweb-").FullName;
    private readonly byte[] word = RandomNumberGenerator.GetBytes(WordBytes);
    private readonly Channel<NetworkStream> idle = Channel.CreateUnbounded<NetworkStream>();
    private readonly ConcurrentDictionary<int, Process> running = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Socket door = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    public CopyPool(StartOrder order, IEventLog log)
    {
        this.order = order;
        this.log = log;
    }

    private string Place => Path.Combine(folder, "door");

    public void Open(int copies)
    {
        door.Bind(new UnixDomainSocketEndPoint(Place));
        door.Listen(copies + 8);
        _ = AcceptAsync(stop.Token);
        for (int i = 0; i < copies; i++)
        {
            StartCopy();
        }
    }

    public async Task<Reply?> AskAsync(Question question, CancellationToken cancellationToken)
    {
        NetworkStream copy = await idle.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Frame.WriteAsync(copy, JsonSerializer.SerializeToUtf8Bytes(question, WireJson.Default.Question), cancellationToken).ConfigureAwait(false);
            byte[] content = await Frame.ReadAsync(copy, Frame.Most, cancellationToken).ConfigureAwait(false);
            Reply? reply = JsonSerializer.Deserialize(content, WireJson.Default.Reply);
            await idle.Writer.WriteAsync(copy, cancellationToken).ConfigureAwait(false);
            return reply;
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or JsonException)
        {
            await copy.DisposeAsync().ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException)
        {
            await copy.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        door.Dispose();
        foreach (Process process in running.Values)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                continue;
            }
        }

        Directory.Delete(folder, recursive: true);
        stop.Dispose();
    }

    private void StartCopy()
    {
        ProcessStartInfo start = new(order.Program) { WorkingDirectory = order.Folder };
        foreach (string argument in order.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["AGNIWEB_PLACE"] = Place;
        start.Environment["AGNIWEB_WORD"] = Convert.ToHexString(word);
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        Process process = Process.Start(start) ?? throw new InvalidOperationException("A copy of the program did not start.");
        running[process.Id] = process;
        _ = WatchAsync(process, stop.Token);
    }

    private async Task WatchAsync(Process process, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        running.TryRemove(process.Id, out _);
        log.Write(new Happening(Events.CopyEnded) { Detail = string.Create(CultureInfo.InvariantCulture, $"exit code {process.ExitCode}") });
        process.Dispose();
        StartCopy();
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Socket socket = await door.AcceptAsync(cancellationToken).ConfigureAwait(false);
            _ = GreetAsync(new NetworkStream(socket, ownsSocket: true), cancellationToken);
        }
    }

    private async Task GreetAsync(NetworkStream copy, CancellationToken cancellationToken)
    {
        bool right = false;
        try
        {
            right = CryptographicOperations.FixedTimeEquals(await Frame.ReadAsync(copy, WordBytes, cancellationToken).ConfigureAwait(false), word);
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException)
        {
            right = false;
        }

        if (right)
        {
            await idle.Writer.WriteAsync(copy, cancellationToken).ConfigureAwait(false);
            return;
        }

        log.Write(new Happening(Events.CopyRefused));
        await copy.DisposeAsync().ConfigureAwait(false);
    }
}
