using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace AgniWeb.Front;

internal sealed class Copy : IDisposable
{
    public const int WordBytes = 32;
    private const int LeastStatus = 200;
    private const int MostStatus = 599;

    private readonly byte[] word = RandomNumberGenerator.GetBytes(WordBytes);
    private readonly Process process = new();
    private readonly TaskCompletionSource<int> number = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<NetworkStream> connection = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? endedBecause;
    private int connected;

    public Task<int> Number => number.Task;

    public Task Connected => connection.Task;

    public bool WasAsked { get; private set; }

    public bool HasAnswered { get; private set; }

    public bool IsEnded => Volatile.Read(ref endedBecause) is not null;

    public Task Ended => ended.Task;

    public void Start(StartOrder order, string place)
    {
        process.StartInfo = new ProcessStartInfo(order.Program) { WorkingDirectory = order.Folder, RedirectStandardInput = true };
        if (OperatingSystem.IsWindows())
        {
            process.StartInfo.KillOnParentExit = true;
        }

        foreach (string argument in order.Arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.StartInfo.Environment["AGNIWEB_PLACE"] = place;
        process.StartInfo.Environment["AGNIWEB_WORD"] = Convert.ToHexString(word);
        process.StartInfo.Environment["DOTNET_EnableDiagnostics"] = "0";
        process.Start();
        number.SetResult(process.Id);
        process.StandardInput.Close();
    }

    public bool HasWord(ReadOnlySpan<byte> said) => CryptographicOperations.FixedTimeEquals(said, word);

    public bool TryConnect(NetworkStream stream) =>
        Interlocked.Exchange(ref connected, 1) == 0 && !IsEnded && connection.TrySetResult(stream);

    public bool IsReady()
    {
        try
        {
            return !IsEnded && connection.Task.IsCompletedSuccessfully && !connection.Task.Result.Socket.Poll(0, SelectMode.SelectRead);
        }
        catch (Exception problem) when (problem is SocketException or ObjectDisposedException)
        {
            return false;
        }
    }

    public async Task<Reply> AskAsync(byte[] question, CancellationToken cancellationToken)
    {
        NetworkStream stream = await connection.Task.ConfigureAwait(false);
        WasAsked = true;
        byte[] tag = RandomNumberGenerator.GetBytes(TaggedFrame.TagBytes);
        await TaggedFrame.WriteAsync(stream, tag, question, cancellationToken).ConfigureAwait(false);
        (ReadOnlyMemory<byte> answeredTag, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        if (!answeredTag.Span.SequenceEqual(tag))
        {
            throw new InvalidDataException("The answer belongs to another question.");
        }

        Reply? reply = JsonSerializer.Deserialize(content.Span, WireJson.Default.Reply);
        if (reply is not { Status: >= LeastStatus and <= MostStatus })
        {
            throw new InvalidDataException("The answer has no right status.");
        }

        HasAnswered = true;
        return reply;
    }

    public void End(string reason)
    {
        if (Interlocked.CompareExchange(ref endedBecause, reason, null) is null)
        {
            CloseConnection();
            Kill();
            ended.TrySetResult();
        }
    }

    public string Tell()
    {
        string reason = Volatile.Read(ref endedBecause) ?? (process.HasExited ? CrashNote.WordsFor(process.ExitCode) : "it ended by itself");
        return process.HasExited ? string.Create(CultureInfo.InvariantCulture, $"{reason}, exit code {process.ExitCode}") : $"{reason}, but it is still running";
    }

    public long Memory()
    {
        try
        {
            process.Refresh();
            return process.WorkingSet64;
        }
        catch (Exception problem) when (problem is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return 0;
        }
    }

    public void CloseConnection()
    {
        Interlocked.Exchange(ref connected, 1);
        if (connection.Task.IsCompletedSuccessfully)
        {
            connection.Task.Result.Dispose();
        }
    }

    public Task WaitForEndAsync(CancellationToken cancellationToken) => process.WaitForExitAsync(cancellationToken);

    public void Dispose()
    {
        CloseConnection();
        process.Dispose();
    }

    private void Kill()
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        catch (Exception problem) when (problem is Win32Exception or AggregateException)
        {
            KillAlone();
        }
    }

    private void KillAlone()
    {
        try
        {
            process.Kill();
        }
        catch (Exception problem) when (problem is InvalidOperationException or Win32Exception)
        {
            return;
        }
    }
}
