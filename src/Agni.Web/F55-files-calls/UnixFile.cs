using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Agni.Web;

internal static class UnixFile
{
    private const int MacNoFollow = 0x100;
    private const int MacCloseOnExec = 0x1000000;
    private const int LinuxNoFollowX64 = 0x20000;
    private const int LinuxNoFollowArm64 = 0x8000;
    private const int LinuxCloseOnExec = 0x80000;

    internal static FileStream? OpenWithoutLinks(string path)
    {
        int descriptor = Open(path, OpenFlags());
        if (descriptor < 0)
        {
            return null;
        }

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        FileStream? stream = null;
        try
        {
            if ((File.GetAttributes(handle) & FileAttributes.Directory) == 0)
            {
                stream = new FileStream(handle, FileAccess.Read, 1, handle.IsAsync);
            }

            return stream is { CanSeek: true } ? stream : null;
        }
        finally
        {
            if (stream is not { CanSeek: true })
            {
                handle.Dispose();
            }
        }
    }

    private static int OpenFlags()
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacNoFollow | MacCloseOnExec;
        }

        int noFollow = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 when OperatingSystem.IsLinux() => LinuxNoFollowX64,
            Architecture.Arm64 when OperatingSystem.IsLinux() => LinuxNoFollowArm64,
            _ => throw new PlatformNotSupportedException("The file store runs on Windows, macOS and Linux on x64 or arm64."),
        };
        return noFollow | LinuxCloseOnExec;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
}
