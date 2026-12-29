using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace AgniWeb.Front;

internal sealed partial class DataChannel(RowProvider provider, Stream input, Stream output) : IAsyncDisposable
{
    private readonly SemaphoreSlim available = new(1, 1);
    private bool broken;

    internal RowProvider Provider => provider;

    internal static DataChannel? Take(string prefix = "AGNIWEB_DATA")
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
            return new DataChannel(selected, incoming, new AnonymousPipeClientStream(PipeDirection.Out, write));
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
        return ready is null ? null : new LocalOperations(provider, ready.Commands, ExchangeAsync);
    }

    public async ValueTask DisposeAsync()
    {
        available.Dispose();
        await input.DisposeAsync().ConfigureAwait(false);
        await output.DisposeAsync().ConfigureAwait(false);
    }

    internal async Task<ReadOnlyMemory<byte>> ExchangeAsync(byte[] payload, CancellationToken cancellationToken)
    {
        await available.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (broken)
            {
                throw new IOException("The private connection to the data program was interrupted.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            broken = true;
            ReadOnlyMemory<byte> reply = await LocalOperations.ExchangeAsync(input, output, payload, cancellationToken)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            broken = false;
            return reply;
        }
        finally
        {
            available.Release();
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
