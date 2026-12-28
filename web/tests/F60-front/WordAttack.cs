using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

namespace AgniWeb.Tests.Front;

internal static class WordAttack
{
    public const string ResultName = "attack.txt";
    public const string StolenName = "stolen.txt";

    public static async Task RunAsync(CancellationToken cancellationToken)
    {
        string place = Environment.GetEnvironmentVariable("AGNIWEB_PLACE")!;
        string word = Environment.GetEnvironmentVariable("AGNIWEB_WORD")!;
        byte[] right = Convert.FromHexString(word);
        FileStream alone;
        try
        {
            alone = new FileStream("one-attacker", FileMode.CreateNew);
        }
        catch (IOException)
        {
            return;
        }

        await using (alone)
        {
            byte[] huge = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(huge, int.MaxValue);
            List<string> results =
            [
                "wrong " + await TryAsync(place, Framed(new byte[right.Length]), cancellationToken).ConfigureAwait(false),
                "empty " + await TryAsync(place, Framed([]), cancellationToken).ConfigureAwait(false),
                "short " + await TryAsync(place, Framed(right[..31]), cancellationToken).ConfigureAwait(false),
                "huge " + await TryAsync(place, huge, cancellationToken).ConfigureAwait(false),
                "late " + await TryAsync(place, null, cancellationToken).ConfigureAwait(false),
            ];
            await File.WriteAllTextAsync(StolenName + ".new", place + "\n" + word, cancellationToken).ConfigureAwait(false);
            File.Move(StolenName + ".new", StolenName);
            while (!File.Exists("go"))
            {
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }

            Task<string> later = LaterAsync(place, right, cancellationToken);
            _ = later.ContinueWith(task => File.WriteAllLines(ResultName, [.. results, "twice " + task.Result]), cancellationToken, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    public static async Task<NetworkStream> ConnectAsync(string place, CancellationToken cancellationToken)
    {
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(place), cancellationToken).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    public static async Task<string> TryAsync(string place, byte[]? said, CancellationToken cancellationToken)
    {
        long begin = Stopwatch.GetTimestamp();
        await using NetworkStream stream = await ConnectAsync(place, cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            if (said is not null)
            {
                await stream.WriteAsync(said, cancellationToken).ConfigureAwait(false);
            }

            int read = await stream.ReadAsync(new byte[1], limit.Token).ConfigureAwait(false);
            return read == 0 ? string.Create(CultureInfo.InvariantCulture, $"closed {Stopwatch.GetElapsedTime(begin).TotalSeconds:0}") : "served";
        }
        catch (OperationCanceledException)
        {
            return "open";
        }
        catch (IOException)
        {
            return string.Create(CultureInfo.InvariantCulture, $"closed {Stopwatch.GetElapsedTime(begin).TotalSeconds:0}");
        }
    }

    public static byte[] Framed(byte[] content)
    {
        byte[] whole = new byte[content.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(whole, content.Length);
        content.CopyTo(whole, 4);
        return whole;
    }

    private static async Task<string> LaterAsync(string place, byte[] word, CancellationToken cancellationToken)
    {
        await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
        return await TryAsync(place, Framed(word), cancellationToken).ConfigureAwait(false);
    }
}
