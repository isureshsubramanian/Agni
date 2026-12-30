using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace AgniWeb.Front;

internal sealed partial class DataChannel(RowProvider provider, Stream input, Stream output, bool requireStop = false) : IAsyncDisposable
{
    private const string Interrupted = "The private connection to the data program was interrupted.";
    private static readonly TimeSpan LongestExchange = TimeSpan.FromSeconds(300);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim available = new(1, 1);
    private bool closing;
    private bool broken;

    internal RowProvider Provider => provider;

    internal static DataChannel? Take(string prefix = "AGNIWEB_DATA", bool requireStop = false)
    {
        string inputName = prefix + "_IN";
        string outputName = prefix + "_OUT";
        string providerName = prefix + "_PROVIDER";
        string? read = Environment.GetEnvironmentVariable(inputName);
        string? write = Environment.GetEnvironmentVariable(outputName);
        string? engine = Environment.GetEnvironmentVariable(providerName);
        if (read is null && write is null && engine is null)
        {
            return null;
        }

        Environment.SetEnvironmentVariable(inputName, null);
        Environment.SetEnvironmentVariable(outputName, null);
        Environment.SetEnvironmentVariable(providerName, null);
        if (!Enum.TryParse(engine, out RowProvider selected) || !Enum.IsDefined(selected) || engine != selected.ToString()
            || read is null || write is null || read == write
            || !MakePrivate(read, PipeDirection.In) || !MakePrivate(write, PipeDirection.Out))
        {
            throw new InvalidDataException("The data program requires two private pipes and a supported database.");
        }

        AnonymousPipeClientStream incoming = new(PipeDirection.In, read);
        try
        {
            return new DataChannel(selected, incoming, new AnonymousPipeClientStream(PipeDirection.Out, write), requireStop);
        }
        catch
        {
            incoming.Dispose();
            throw;
        }
    }

    internal async Task<LocalOperations?> OpenAsync(ApprovedActions approved, CancellationToken cancellationToken)
    {
        ReadNotice? ready = await ReadNotice.ReadAsync(input, approved, cancellationToken).ConfigureAwait(false);
        return ready is null || requireStop && !ready.CanStop
            ? null : new LocalOperations(provider, ready.Commands, ExchangeAsync, requireStop);
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (closing)
            {
                return;
            }

            closing = true;
        }

        await lifetime.CancelAsync().ConfigureAwait(false);
        await available.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        available.Dispose();
        lifetime.Dispose();
        try
        {
            await input.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await output.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task<ReadOnlyMemory<byte>> ExchangeAsync(byte[] payload, CancellationToken cancellationToken)
    {
        Task turn;
        lock (gate)
        {
            if (closing)
            {
                throw new IOException(Interrupted);
            }

            turn = available.WaitAsync(cancellationToken);
        }

        await turn.ConfigureAwait(false);
        return await WaitForReplyAsync(OwnExchangeAsync(payload, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReadOnlyMemory<byte>> OwnExchangeAsync(byte[] payload, CancellationToken cancellationToken)
    {
        try
        {
            if (broken || lifetime.IsCancellationRequested)
            {
                throw new IOException(Interrupted);
            }

            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            limit.CancelAfter(LongestExchange);
            cancellationToken.ThrowIfCancellationRequested();
            broken = true;
            Task<ReadOnlyMemory<byte>> pending = LocalOperations.ExchangeAsync(input, output, payload,
                requireStop ? cancellationToken : null, limit.Token);
            ReadOnlyMemory<byte> reply = await WaitForReplyAsync(pending, limit.Token).ConfigureAwait(false);
            broken = false;
            return reply;
        }
        catch (OperationCanceledException) when (broken)
        {
            throw new IOException(Interrupted);
        }
        finally
        {
            available.Release();
        }
    }

    private static async Task<ReadOnlyMemory<byte>> WaitForReplyAsync(Task<ReadOnlyMemory<byte>> pending, CancellationToken cancellationToken)
    {
        try
        {
            return await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = pending.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    private static bool MakePrivate(string text, PipeDirection direction)
    {
        if (!nint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out nint handle)
            || handle <= 2 || handle.ToString(CultureInfo.InvariantCulture) != text)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            const uint inherit = 1;
            return handle != GetStdHandle(-10) && handle != GetStdHandle(-11) && handle != GetStdHandle(-12)
                && GetHandleInformation(handle, out uint flags) != 0 && (flags & inherit) != 0
                && SetHandleInformation(handle, inherit, 0) != 0;
        }

        const int getDescriptorFlags = 1;
        const int getFileFlags = 3;
        const int closeOnExec = 1;
        const int accessMode = 3;
        const uint macCloseOnExec = 0x20006601;
        const uint linuxCloseOnExec = 0x5451;
        return (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && handle <= int.MaxValue
            && Fcntl((int)handle, getDescriptorFlags) == 0
            && (Fcntl((int)handle, getFileFlags) & accessMode) == (direction == PipeDirection.In ? 0 : 1)
            && Ioctl((int)handle, OperatingSystem.IsMacOS() ? macCloseOnExec : linuxCloseOnExec) == 0
            && Fcntl((int)handle, getDescriptorFlags) == closeOnExec;
    }

    [LibraryImport("libc", EntryPoint = "fcntl")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Fcntl(int descriptor, int request);

    [LibraryImport("libc", EntryPoint = "ioctl")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int Ioctl(int descriptor, nuint request);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetStdHandle(int stream);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GetHandleInformation(nint handle, out uint flags);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int SetHandleInformation(nint handle, uint mask, uint flags);
}
