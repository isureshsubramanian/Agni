using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace AgniWatch;

internal static partial class SecretFileHandle
{
    private const string Ordinary = "web.secrets is not an ordinary file. Replace it with a private file.";
    private const string Links = "web.secrets must not have links. Create a new private file.";
    private const string Rights = "The permissions on web.secrets are unsafe. Restrict access to your account as for the security log.";

    internal static FileStream Open(string path) =>
        OperatingSystem.IsWindows() ? OpenWindows(path) : OpenUnix(path, privateFile: true);

    internal static FileStream OpenUnix(string path, bool privateFile = false)
    {
        bool mac = OperatingSystem.IsMacOS();
        int noFollow = mac ? 0x100 : RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 0x8000 : 0x20000;
        int nonBlock = mac ? 0x4 : 0x800;
        int closeOnExec = mac ? 0x1000000 : 0x80000;
        int descriptor = UnixOpen(path, noFollow | nonBlock | closeOnExec);
        if (descriptor < 0)
        {
            throw new IOException("The file could not be opened safely.");
        }

        SafeFileHandle handle = new((IntPtr)descriptor, ownsHandle: true);
        try
        {
            if (privateFile)
            {
                CheckUnix(descriptor, mac);
            }

            return new FileStream(handle, FileAccess.Read, bufferSize: 1);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void CheckUnix(int descriptor, bool mac)
    {
        const uint fields = 0xf;
        const ushort kind = 0xf000;
        const ushort regular = 0x8000;
        const ushort rights = 0xfff;
        const ushort ownerReadWrite = 0x180;
        ushort mode;
        uint owner;
        uint links;
        if (mac)
        {
            int result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? MacStatInode64(descriptor, out MacFile info)
                : MacStat(descriptor, out info);
            if (result != 0)
            {
                throw new SecretProblem(Ordinary);
            }

            (mode, owner, links) = (info.Mode, info.Owner, info.Links);
        }
        else
        {
            const int emptyPath = 0x1000;
            if (LinuxStat(descriptor, "", emptyPath, fields, out LinuxFile info) != 0 || (info.Fields & fields) != fields)
            {
                throw new SecretProblem(Ordinary);
            }

            (mode, owner, links) = (info.Mode, info.Owner, info.Links);
        }

        if ((mode & kind) != regular)
        {
            throw new SecretProblem(Ordinary);
        }

        if (links != 1)
        {
            throw new SecretProblem(Links);
        }

        if ((mode & rights) != ownerReadWrite || owner != EffectiveUser() || (mac && HasMacAcl(descriptor)))
        {
            throw new SecretProblem(Rights);
        }
    }

    private static bool HasMacAcl(int descriptor)
    {
        const int extended = 0x100;
        const int noEntry = 2;
        IntPtr acl = MacAcl(descriptor, extended);
        if (acl == IntPtr.Zero)
        {
            return Marshal.GetLastPInvokeError() != noEntry;
        }

        _ = FreeMacAcl(acl);
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static FileStream OpenWindows(string path)
    {
        const uint genericRead = 0x80000000;
        const uint shareRead = 1;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint overlapped = 0x40000000;
        SafeFileHandle handle = WindowsOpen(path, genericRead, shareRead, IntPtr.Zero, openExisting, openReparsePoint | overlapped, IntPtr.Zero);
        FileStream? stream = null;
        try
        {
            if (handle.IsInvalid || FileType(handle) != 1 || FileInfo(handle, out WindowsFile info) == 0
                || ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                throw new SecretProblem(Ordinary);
            }

            if (SecretSource.IsLink((FileAttributes)info.Attributes) || info.Links != 1)
            {
                throw new SecretProblem(Links);
            }

            stream = new FileStream(handle, FileAccess.Read, bufferSize: 1, isAsync: true);
            WindowsLogRights.CheckFile(stream, path);
            return stream;
        }
        catch
        {
            stream?.Dispose();
            handle.Dispose();
            throw;
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnixOpen(string path, int flags);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint EffectiveUser();

    [LibraryImport("libc", EntryPoint = "fstat")]
    private static partial int MacStat(int descriptor, out MacFile info);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64")]
    private static partial int MacStatInode64(int descriptor, out MacFile info);

    [LibraryImport("libc", EntryPoint = "acl_get_fd_np", SetLastError = true)]
    private static partial IntPtr MacAcl(int descriptor, int type);

    [LibraryImport("libc", EntryPoint = "acl_free")]
    private static partial int FreeMacAcl(IntPtr acl);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxStat(int descriptor, string path, int flags, uint mask, out LinuxFile info);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle WindowsOpen(string path, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileType")]
    private static partial uint FileType(SafeFileHandle handle);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle")]
    private static partial int FileInfo(SafeFileHandle handle, out WindowsFile info);

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct MacFile
    {
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort Links;
        [FieldOffset(16)] public uint Owner;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFile
    {
        [FieldOffset(0)] public uint Fields;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WindowsFile
    {
        [FieldOffset(0)] public uint Attributes;
        [FieldOffset(40)] public uint Links;
    }
}
