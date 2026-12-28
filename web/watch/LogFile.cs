using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AgniWatch;

internal sealed partial class LogFile : IDisposable
{
    private const string Name = "security.log";
    private const int CurrentDirectory = -100;
    private const int EmptyPath = 0x1000;
    private const int NoFollowStat = 0x100;
    private const uint StatFields = 0x30F;
    private const int CloseOnExec = 0x80000;
    private const int ReadWrite = 2;
    private const int Create = 0x40;
    private const int NonBlocking = 0x800;
    private const int SetOpenFileLock = 37;
    private const short WriteLock = 1;
    private const ushort DirectoryMode = 0x41C0;
    private const ushort FileMode = 0x8180;

    private readonly string path;
    private readonly SafeFileHandle directory;
    private readonly Stat folderStat;
    private readonly Stat fileStat;

    private LogFile(string path, SafeFileHandle directory, Stat folderStat, Stat fileStat, FileStream stream)
    {
        this.path = path;
        this.directory = directory;
        this.folderStat = folderStat;
        this.fileStat = fileStat;
        Stream = stream;
    }

    public FileStream Stream { get; }

    public static LogFile Open(string path)
    {
        if (!Supported)
        {
            throw new IOException("Private security log files require Linux x64 or arm64.");
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        int openDirectory = arm ? 0x4000 : 0x10000;
        int noFollow = NoFollow;
        SafeFileHandle directory = OpenAt(CurrentDirectory, path, CloseOnExec | openDirectory | noFollow, 0);
        try
        {
            int fd = Descriptor(directory);
            Stat folder = Check(fd, "", EmptyPath, DirectoryMode);
            SafeFileHandle file = OpenAt(fd, Name, CloseOnExec | noFollow | ReadWrite | Create | NonBlocking, 0x180);
            try
            {
                Stat entry = Check(Descriptor(file), "", EmptyPath, FileMode);
                FileLock writer = new() { Type = WriteLock };
                if (LockFile(file, SetOpenFileLock, in writer) != 0)
                {
                    throw new IOException("The security log is in use.");
                }

                return new LogFile(path, directory, folder, entry, new FileStream(file, FileAccess.ReadWrite, 1));
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    public static FileStream OpenRead(string path)
    {
        if (!Supported)
        {
            throw new IOException("Private security log files require Linux x64 or arm64.");
        }

        SafeFileHandle file = OpenAt(CurrentDirectory, path, CloseOnExec | NoFollow | NonBlocking, 0);
        try
        {
            Check(Descriptor(file), "", EmptyPath, FileMode);
            return new FileStream(file, FileAccess.Read, 1);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void CheckPlace()
    {
        Stat folder = Check(CurrentDirectory, path, NoFollowStat, DirectoryMode);
        Stat entry = Check(Descriptor(directory), Name, NoFollowStat, FileMode);
        if (!folder.SameFile(folderStat) || !entry.SameFile(fileStat) || entry.Size != (ulong)Stream.Position)
        {
            throw new IOException("The security log or its folder changed.");
        }
    }

    public void Dispose()
    {
        Stream.Dispose();
        directory.Dispose();
    }

    private static int NoFollow => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;

    [System.Runtime.Versioning.SupportedOSPlatformGuard("linux")]
    private static bool Supported => OperatingSystem.IsLinux()
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;

    private static int Descriptor(SafeFileHandle file)
    {
        if (file.IsInvalid)
        {
            throw new IOException("The security log cannot be opened.");
        }

        return (int)file.DangerousGetHandle();
    }

    private static Stat Check(int fd, string name, int flags, ushort mode)
    {
        if (StatAt(fd, name, flags, StatFields, out Stat stat) != 0 || (stat.Mask & StatFields) != StatFields
            || stat.Mode != mode || stat.Owner != EffectiveUser() || (mode == FileMode && stat.Links != 1))
        {
            throw new IOException("The security log is not a private regular file in a private folder.");
        }

        return stat;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;

        public readonly bool SameFile(Stat other) =>
            Inode == other.Inode && DeviceMajor == other.DeviceMajor && DeviceMinor == other.DeviceMinor;
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8)]
    private static partial SafeFileHandle OpenAt(int directory, string path, int flags, uint mode);

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatAt(int directory, string path, int flags, uint mask, out Stat stat);

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct FileLock
    {
        [FieldOffset(0)] public short Type;
    }

    [LibraryImport("libc", EntryPoint = "fcntl")]
    private static partial int LockFile(SafeFileHandle file, int command, in FileLock range);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint EffectiveUser();
}
