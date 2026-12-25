using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Agni.Web;

internal static class WindowsFile
{
    private const uint ReadAccess = 0x80000000;
    private const uint OpenExisting = 3;
    private const uint OpenLinkItself = 0x00200000;
    private const uint Overlapped = 0x40000000;

    internal static FileStream? OpenWithoutLinks(string path)
    {
        string exact = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        SafeFileHandle handle = CreateFile(exact, ReadAccess, FileShare.Read | FileShare.Delete, IntPtr.Zero, OpenExisting,
            OpenLinkItself | Overlapped, IntPtr.Zero);
        FileStream? stream = null;
        try
        {
            if (!handle.IsInvalid &&
                (File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0)
            {
                stream = new FileStream(handle, FileAccess.Read, 1, isAsync: true);
            }

            return stream;
        }
        finally
        {
            if (stream is null)
            {
                handle.Dispose();
            }
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security, uint creation,
        uint flags, IntPtr template);
}
