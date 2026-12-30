using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Agni.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Agni.Cli;

internal static class FilePaths
{
    public static string TemporaryVariable => OperatingSystem.IsWindows() ? "TMP" : "TMPDIR";

    public static string PrivateFolder(string start)
    {
        try
        {
            return Directory.CreateTempSubdirectory(start).FullName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string temporary = Path.GetTempPath();
            throw new FileWriteException(temporary, Directory.Exists(temporary)
                ? "Agni cannot make a temporary folder there"
                : $"the folder for temporary files does not exist. Create it, or set {TemporaryVariable} to a folder that exists", exception);
        }
    }

    public static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    public static string Resolve(string path)
    {
        string openedPath = Path.GetFullPath(path);
        int links = 0;
        string target = Walk(openedPath, Path.GetPathRoot(openedPath)!, ref links);
        EnsureSame(openedPath, target);
        return target;
    }

    public static void EnsureSame(string path, string target)
    {
        if (FileIdentity.Read(Path.GetFullPath(path)) != FileIdentity.Read(target))
        {
            throw new IOException("the file opened by the command differs from its resolved path");
        }
    }

    private static string Walk(string path, string parent, ref int links)
    {
        string? root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root))
        {
            parent = Path.IsPathFullyQualified(path) ? root : Path.GetPathRoot(Path.GetFullPath(path, parent))!;
            path = path[root.Length..];
        }

        string[] parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (string part in parts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                parent = Path.GetDirectoryName(parent) ?? parent;
                continue;
            }

            string candidate = Path.Combine(parent, part);
            if (new FileInfo(candidate).LinkTarget is { } link)
            {
                if (++links > 40)
                {
                    throw new IOException("there are too many symbolic links in the path");
                }

                parent = Walk(link, parent, ref links);
            }
            else
            {
                parent = candidate;
            }
        }

        return parent;
    }
}

[SuppressMessage("Interoperability", "SYSLIB1054:Use LibraryImportAttribute instead of DllImportAttribute",
    Justification = "The CLI does not enable unsafe code.")]
internal readonly record struct FileIdentity(ulong Volume, ulong Index, ulong IndexHigh = 0)
{
    public static FileIdentity? Read(string path) => Read(path, out _);

    public static FileIdentity? Read(string path, out uint linkCount)
    {
        linkCount = 0;
        if (!File.Exists(path))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return ReadWindows(path);
        }

        if (OperatingSystem.IsMacOS())
        {
            int result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? MacStatInode64(path, out MacFileInfo info)
                : MacStat(path, out info);
            linkCount = info.LinkCount;
            return result == 0 ? new FileIdentity(info.Device, info.Inode) : null;
        }

        if (OperatingSystem.IsLinux())
        {
            return ReadLinux(path, out linkCount);
        }

        return null;
    }

    internal static FileIdentity? ReadWindows(string path)
    {
        const int OpenExisting = 3;
        const int BackupSemantics = 0x02000000;
        const int FileIdInfo = 18;
        using SafeFileHandle handle = OpenWindows(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, OpenExisting, BackupSemantics, 0);
        return !handle.IsInvalid && GetFileInformationByHandleEx(handle, FileIdInfo, out WindowsFileInfo info, 24)
            ? new FileIdentity(info.Volume, info.Index, info.IndexHigh)
            : null;
    }

    private static FileIdentity? ReadLinux(string path, out uint linkCount)
    {
        const int CurrentDirectory = -100;
        const uint StatInode = 0x100;
        const uint StatLinks = 4;
        linkCount = 0;
        LinuxFileInfo info;
        int result;
        try
        {
            result = LinuxStat(CurrentDirectory, path, 0, StatInode | StatLinks, out info);
        }
        catch (EntryPointNotFoundException)
        {
            int number = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => 332,
                Architecture.X86 => 383,
                Architecture.Arm => 397,
                Architecture.Arm64 or Architecture.LoongArch64 or Architecture.RiscV64 => 291,
                Architecture.S390x => 379,
                Architecture.Ppc64le => 383,
                _ => -1,
            };
            if (number < 0)
            {
                return null;
            }

            result = (int)LinuxSyscall(number, CurrentDirectory, path, 0, StatInode | StatLinks, out info);
        }

        linkCount = (info.Mask & StatLinks) != 0 ? info.LinkCount : 0;
        return result == 0 && (info.Mask & StatInode) != 0
            ? new FileIdentity(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode)
            : null;
    }

    public static bool HasUnixMetadata(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            return HasOwnAttributes(names => LinuxListAttributes(path, names, (nuint)(names?.Length ?? 0)));
        }

        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        if (HasOwnAttributes(names => MacListAttributes(path, names, (nuint)(names?.Length ?? 0), 0)))
        {
            return true;
        }

        const int ExtendedAcl = 0x100;
        nint acl = MacGetAcl(path, ExtendedAcl);
        if (acl == 0)
        {
            return false;
        }

        try
        {
            return MacGetAclEntry(acl, 0, out _) == 0;
        }
        finally
        {
            _ = MacFreeAcl(acl);
        }
    }

    private static bool HasOwnAttributes(Func<byte[]?, nint> list)
    {
        nint size = list(null);
        if (size <= 0)
        {
            return false;
        }

        byte[] names = new byte[size];
        nint length = list(names);
        return length < 0 || Encoding.UTF8.GetString(names, 0, (int)length)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Any(static name => name is not ("com.apple.provenance" or "com.apple.lastuseddate#PS" or "security.selinux"));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileInfo
    {
        public ulong Volume;
        public ulong Index;
        public ulong IndexHigh;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct MacFileInfo
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(6)] public ushort LinkCount;
        [FieldOffset(8)] public ulong Inode;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileInfo
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint LinkCount;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle OpenWindows(string path, int access, FileShare share, nint security, int mode, int flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out WindowsFileInfo info, uint size);

    [DllImport("libSystem.B.dylib", EntryPoint = "stat")]
    private static extern int MacStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out MacFileInfo info);

    [DllImport("libSystem.B.dylib", EntryPoint = "stat$INODE64")]
    private static extern int MacStatInode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out MacFileInfo info);

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int LinuxStat(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out LinuxFileInfo info);

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern nint LinuxSyscall(nint number, int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out LinuxFileInfo info);

    [DllImport("libc", EntryPoint = "listxattr")]
    private static extern nint LinuxListAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[]? names, nuint size);

    [DllImport("libSystem.B.dylib", EntryPoint = "listxattr")]
    private static extern nint MacListAttributes([MarshalAs(UnmanagedType.LPUTF8Str)] string path, byte[]? names, nuint size, int options);

    [DllImport("libSystem.B.dylib", EntryPoint = "acl_get_file")]
    private static extern nint MacGetAcl([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int type);

    [DllImport("libSystem.B.dylib", EntryPoint = "acl_get_entry")]
    private static extern int MacGetAclEntry(nint acl, int entry, out nint result);

    [DllImport("libSystem.B.dylib", EntryPoint = "acl_free")]
    private static extern int MacFreeAcl(nint acl);
}
