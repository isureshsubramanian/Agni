using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Channels;

namespace AgniWeb;

public static class Wire
{
    public const string PlaceName = "AGNIWEB_PLACE";
    public const string WordName = "AGNIWEB_WORD";

    private static readonly string[] Packed = ["agniweb-front.dll", "agniweb-front.runtimeconfig.json", "agniweb-front.deps.json", "AgniWeb.Core.dll", "Agni.Watch.dll"];

    private const string UnpackPrefix = "agniweb-front-";
    private const int EndedWithoutFront = 1;

    private static readonly TimeSpan OwnEnd = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(40);
    private static readonly Channel<(ReadOnlyMemory<byte> Tag, ReadOnlyMemory<byte> Content)> asked = Channel.CreateUnbounded<(ReadOnlyMemory<byte>, ReadOnlyMemory<byte>)>();

    private static NetworkStream? stream;
    private static IDisposable[] signals = [];
    private static Question question = new("", "", "");
    private static ReadOnlyMemory<byte> tag;
    private static int opened;
    private static int isTaken;

    public static async Task<bool> Open(string site)
    {
        if (Interlocked.Exchange(ref opened, 1) == 1)
        {
            await Console.Error.WriteLineAsync("Not started: a program can open its website only once.").ConfigureAwait(false);
            Environment.ExitCode = 1;
            return false;
        }

        string? place = Environment.GetEnvironmentVariable(PlaceName);
        string? word = Environment.GetEnvironmentVariable(WordName);
        Environment.SetEnvironmentVariable(PlaceName, null);
        Environment.SetEnvironmentVariable(WordName, null);
        if (place is null || word is null)
        {
            await StartAsync(site).ConfigureAwait(false);
            return false;
        }

        signals = OnStopSignals(static () => { });
        return await ConnectAsync(place, word).ConfigureAwait(false);
    }

    public static void Refuse(string reason)
    {
        Console.Error.WriteLine($"Not started: {reason}");
        Environment.ExitCode = 1;
    }

    public static async Task<bool> Next()
    {
        if (stream is null)
        {
            return false;
        }

        if (Volatile.Read(ref isTaken) == 1)
        {
            await Answer(500, "").ConfigureAwait(false);
        }

        while (await asked.Reader.WaitToReadAsync().ConfigureAwait(false) && asked.Reader.TryRead(out (ReadOnlyMemory<byte> Tag, ReadOnlyMemory<byte> Content) next))
        {
            tag = next.Tag;
            Volatile.Write(ref isTaken, 1);
            question = JsonSerializer.Deserialize(next.Content.Span, WireJson.Default.Question) ?? throw new InvalidDataException("The front program sent nothing.");
            if (question.Address.Length > 0)
            {
                return true;
            }

            await Answer(200, "").ConfigureAwait(false);
        }

        return false;
    }

    public static string AskedAddress() => question.Address;

    public static string AskedPerson() => question.Person;

    public static string AskedBody() => question.Body;

    public static Task Answer(long status, string body) =>
        SendAsync(new Reply(checked((int)status), body), CancellationToken.None);

    public static Task AnswerFrom(string action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        return SendAsync(new Reply(200, "") { Action = action }, CancellationToken.None);
    }

    private static async Task SendAsync(Reply reply, CancellationToken cancellationToken)
    {
        if (stream is null)
        {
            throw new InvalidOperationException("The website is not open.");
        }

        byte[] content = JsonSerializer.SerializeToUtf8Bytes(reply, WireJson.Default.Reply);
        if (content.Length > Frame.Most - TaggedFrame.TagBytes)
        {
            await Console.Error.WriteLineAsync("An answer was too large to be sent.".AsMemory(), cancellationToken).ConfigureAwait(false);
            content = JsonSerializer.SerializeToUtf8Bytes(new Reply(500, ""), WireJson.Default.Reply);
        }

        if (Interlocked.Exchange(ref isTaken, 0) == 0)
        {
            throw new InvalidOperationException("This request has its answer already.");
        }

        try
        {
            await TaggedFrame.WriteAsync(stream, tag, content, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return;
        }
    }

    private static async Task<bool> ConnectAsync(string place, string word)
    {
        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(place)).ConfigureAwait(false);
            stream = new NetworkStream(socket, ownsSocket: true);
            await Frame.WriteAsync(stream, Convert.FromHexString(word), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is SocketException or IOException)
        {
            socket.Dispose();
            stream = null;
            await Console.Error.WriteLineAsync("A copy of the program could not reach its front program and ends.").ConfigureAwait(false);
            Environment.ExitCode = EndedWithoutFront;
            return false;
        }

        _ = ListenAsync(stream);
        return true;
    }

    private static async Task ListenAsync(NetworkStream front)
    {
        try
        {
            while (true)
            {
                (ReadOnlyMemory<byte>, ReadOnlyMemory<byte>) next = await TaggedFrame.ReadAsync(front, CancellationToken.None).ConfigureAwait(false);
                asked.Writer.TryWrite(next);
            }
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or ObjectDisposedException)
        {
            asked.Writer.TryComplete();
        }

        if (Volatile.Read(ref isTaken) == 0)
        {
            await Task.Delay(OwnEnd).ConfigureAwait(false);
        }

        Environment.Exit(EndedWithoutFront);
    }

    private static IDisposable[] OnStopSignals(Action act)
    {
        void Handle(PosixSignalContext signal)
        {
            signal.Cancel = true;
            act();
        }

        return
        [
            PosixSignalRegistration.Create(PosixSignal.SIGINT, Handle),
            PosixSignalRegistration.Create(PosixSignal.SIGTERM, Handle),
            PosixSignalRegistration.Create(PosixSignal.SIGHUP, Handle),
            PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Handle),
        ];
    }

    private static async Task StartAsync(string site)
    {
        try
        {
            await RunFrontAsync(site, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception)
        {
            await Console.Error.WriteLineAsync($"Not started: {(problem is JsonException ? "the description of the website has a number that is too large, for example a port or a size limit." : problem.Message)}").ConfigureAwait(false);
            Environment.ExitCode = 1;
        }
    }

    private static async Task RunFrontAsync(string siteText, CancellationToken cancellationToken)
    {
        Site site = JsonSerializer.Deserialize(siteText, WireJson.Default.Site) ?? throw new InvalidDataException("The site is empty.");
        string program = Environment.ProcessPath ?? throw new InvalidOperationException("The program does not know its own place.");
        string[] line = Environment.GetCommandLineArgs();
        bool byDotnet = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        StartOrder order = new(site, "", Environment.CurrentDirectory, program, byDotnet ? line : line[1..]);

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            await RunAsync(new ProcessStartInfo(FrontFile.Find(AppContext.BaseDirectory)), order, cancellationToken).ConfigureAwait(false);
            return;
        }

        using PrivateFolder unpacked = PrivateFolder.Create(UnpackPrefix);
        unpacked.RemoveLeftOver(UnpackPrefix);
        await RunAsync(await PackedFrontAsync(unpacked.Place, cancellationToken).ConfigureAwait(false), order, cancellationToken).ConfigureAwait(false);
    }

    private static async Task RunAsync(ProcessStartInfo start, StartOrder order, CancellationToken cancellationToken)
    {
        start.RedirectStandardInput = true;
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        using CancellationTokenSource stop = new();
        signals = OnStopSignals(stop.Cancel);
        using Process front = FrontFile.Start(start);
        try
        {
            await Frame.WriteAsync(front.StandardInput.BaseStream, JsonSerializer.SerializeToUtf8Bytes(order, WireJson.Default.StartOrder), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            await front.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            throw new IOException($"{FrontFile.Name} ended before it knew what to do. Build the website again and copy all its files.");
        }

        await FollowAsync(front, stop.Token).ConfigureAwait(false);
        foreach (IDisposable signal in signals)
        {
            signal.Dispose();
        }
    }

    private static async Task FollowAsync(Process front, CancellationToken stop)
    {
        try
        {
            await front.WaitForExitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            front.StandardInput.Close();
            await StopAsync(front).ConfigureAwait(false);
        }

        Environment.ExitCode = front.ExitCode;
        if (front.ExitCode is not (0 or 1 or 2))
        {
            await Console.Error.WriteLineAsync("The website stopped: its front program ended unexpectedly.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task StopAsync(Process front)
    {
        using CancellationTokenSource limit = new(LongestStop);
        try
        {
            await front.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            front.Kill(entireProcessTree: true);
            await front.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<ProcessStartInfo> PackedFrontAsync(string unpackInto, CancellationToken cancellationToken)
    {
        foreach (string name in Packed)
        {
            await using Stream packed = typeof(Wire).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException($"The library lacks its part {name}.");
            await using FileStream file = new(Path.Combine(unpackInto, name), FileMode.CreateNew, FileAccess.Write);
            await packed.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        ProcessStartInfo start = new(FrontFile.Dotnet(RuntimeEnvironment.GetRuntimeDirectory()));
        start.ArgumentList.Add(Path.Combine(unpackInto, Packed[0]));
        return start;
    }
}
