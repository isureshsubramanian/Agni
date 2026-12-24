using System.Runtime.InteropServices;

namespace Agni.Runtime;

internal sealed partial class StandardOutput(Stream fallback) : Stream
{
    private const int UnixOutput = 1;

    private const int UnixInterrupted = 4;

    private const int UnixReadMarks = 1;

    private const int UnixPrivateMark = 1;

    private const int UnixBrokenPipe = 32;

    private const int WindowsBrokenPipe = 109;

    private const int WindowsClosingPipe = 232;

    private readonly int _descriptor = OperatingSystem.IsWindows() ? -1 : UnixDuplicate(UnixOutput);

    private volatile bool _closed;

    public bool IsClosed => _closed;

    public static bool WasOpenAtStart(int unixDescriptor)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        int marks = UnixControl(unixDescriptor, UnixReadMarks);
        return marks >= 0 && (marks & UnixPrivateMark) == 0;
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty && !_closed)
        {
            int written = OperatingSystem.IsWindows() ? WriteWindows(buffer) : WriteUnix(buffer);
            if (written < 0)
            {
                fallback.Write(buffer);
                return;
            }

            buffer = buffer[written..];
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled(cancellationToken);
        }

        Write(buffer.Span);
        return ValueTask.CompletedTask;
    }

    public override void Flush() => fallback.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    private unsafe int WriteUnix(ReadOnlySpan<byte> buffer)
    {
        if (_descriptor < 0)
        {
            return -1;
        }

        fixed (byte* start = buffer)
        {
            nint written = UnixWrite(_descriptor, start, (nuint)buffer.Length);
            return written >= 0 ? (int)written : Failed(Marshal.GetLastPInvokeError());
        }
    }

    private unsafe int WriteWindows(ReadOnlySpan<byte> buffer)
    {
        fixed (byte* start = buffer)
        {
            return WriteFile(WindowsConsole.GetStdHandle(WindowsConsole.StandardOutput), start, (uint)buffer.Length, out uint written, 0)
                ? (int)written
                : Failed(Marshal.GetLastPInvokeError());
        }
    }

    private int Failed(int error)
    {
        if (OperatingSystem.IsWindows() ? error is WindowsBrokenPipe or WindowsClosingPipe : error == UnixBrokenPipe)
        {
            _closed = true;
            return 0;
        }

        return !OperatingSystem.IsWindows() && error == UnixInterrupted ? 0 : -1;
    }

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static unsafe partial nint UnixWrite(int descriptor, byte* buffer, nuint count);

    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int UnixControl(int descriptor, int request);

    [LibraryImport("libc", EntryPoint = "dup", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int UnixDuplicate(int descriptor);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool WriteFile(nint handle, byte* buffer, uint count, out uint written, nint overlapped);
}
