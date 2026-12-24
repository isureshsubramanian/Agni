using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

namespace Agni.Runtime;

internal static partial class WindowsConsole
{
    public const int StandardOutput = -11;

    public const int StandardError = -12;

    private static readonly nint InvalidHandle = -1;

    public static bool TryOpen(int standardHandle, [NotNullWhen(true)] out TextWriter? writer)
    {
        writer = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        nint handle = GetStdHandle(standardHandle);
        if (handle == 0 || handle == InvalidHandle || !GetConsoleMode(handle, out _))
        {
            return false;
        }

        writer = new ConsoleWriter(handle);
        return true;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial nint GetStdHandle(int which);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(nint handle, out uint mode);

    [LibraryImport("kernel32.dll", EntryPoint = "WriteConsoleW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool WriteConsole(nint handle, char* buffer, uint count, out uint written, nint reserved);

    private sealed class ConsoleWriter(nint handle) : TextWriter
    {
        private readonly Lock _gate = new();
        private char _heldHighSurrogate;

        public override Encoding Encoding => Encoding.Unicode;

        public override void Write(char value) => Write(new ReadOnlySpan<char>(in value));

        public override void Write(char[] buffer, int index, int count) => Write(buffer.AsSpan(index, count));

        public override void Write(string? value) => Write(value.AsSpan());

        public override void WriteLine() => Write(CoreNewLine.AsSpan());

        public override void WriteLine(string? value) => Write(string.Concat(value, new string(CoreNewLine)));

        public override void Write(ReadOnlySpan<char> buffer)
        {
            if (buffer.IsEmpty)
            {
                return;
            }

            lock (_gate)
            {
                if (_heldHighSurrogate != '\0')
                {
                    Span<char> pair = [_heldHighSurrogate, buffer[0]];
                    _heldHighSurrogate = '\0';
                    WriteAll(pair);
                    buffer = buffer[1..];
                    if (buffer.IsEmpty)
                    {
                        return;
                    }
                }

                if (char.IsHighSurrogate(buffer[^1]))
                {
                    _heldHighSurrogate = buffer[^1];
                    buffer = buffer[..^1];
                }

                WriteAll(buffer);
            }
        }

        public override void Flush()
        {
            lock (_gate)
            {
                if (_heldHighSurrogate != '\0')
                {
                    Span<char> single = [_heldHighSurrogate];
                    _heldHighSurrogate = '\0';
                    WriteAll(single);
                }
            }
        }

        private unsafe void WriteAll(ReadOnlySpan<char> buffer)
        {
            while (!buffer.IsEmpty)
            {
                uint written;
                fixed (char* start = buffer)
                {
                    if (!WriteConsole(handle, start, (uint)buffer.Length, out written, 0) || written == 0)
                    {
                        return;
                    }
                }

                buffer = buffer[(int)Math.Min(written, (uint)buffer.Length)..];
            }
        }
    }
}
