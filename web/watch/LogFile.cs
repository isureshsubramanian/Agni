namespace AgniWatch;

internal sealed class LogFile : IDisposable
{
    internal const string Name = "security.log";
    private const string LockName = "security.lock";
    private const UnixFileMode PrivateFolder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string folder;
    private readonly string path;
    private readonly FileStream only;

    private LogFile(string folder, string path, FileStream only, FileStream stream)
    {
        this.only = only;
        this.folder = folder;
        this.path = path;
        Stream = stream;
    }

    public FileStream Stream { get; private set; }

    public void Retire(string name)
    {
        CheckPlace();
        Stream.Dispose();
        File.Move(path, Path.Combine(folder, name), overwrite: false);
    }

    public void Reopen() => Stream = OpenPrivate(path, FileShare.Read);

    public static LogFile Open(string folder, string name = Name)
    {
        MakeFolder(folder);
        FileStream only = OpenOnly(Path.Combine(folder, LockName));
        try
        {
            string path = Path.Combine(folder, name);
            FileStream stream = OpenPrivate(path, FileShare.Read);
            return new LogFile(folder, path, only, stream);
        }
        catch
        {
            only.Dispose();
            throw;
        }
    }

    private static FileStream OpenOnly(string path)
    {
        try
        {
            return OpenPrivate(path, FileShare.None);
        }
        catch (IOException problem) when (problem is not LogProblemException && File.Exists(path))
        {
            throw new LogProblemException("Another running website already uses this log folder.", problem);
        }
    }

    private static FileStream OpenPrivate(string path, FileShare share) =>
        OpenChecked(path, new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = share, BufferSize = 1,
        });

    internal static FileStream CreatePrivate(string path, FileStreamOptions options)
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsLogRights.CreateFile(path, options);
        }

        options.UnixCreateMode = PrivateFile;
        return new FileStream(path, options);
    }

    internal static void MakeFolder(string folder)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(folder)) is { } parent && !Directory.Exists(parent))
        {
            MakeFolder(parent);
        }

        if (OperatingSystem.IsWindows())
        {
            WindowsLogRights.CreateFolder(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, PrivateFolder);
        }

        CheckFolder(folder);
    }

    public static void CheckReadable(string folder, bool privateRead = true)
    {
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(folder);
        }

        CheckFolder(folder, privateRead);
    }

    public static FileStream OpenRead(string path, FileOptions options = FileOptions.None) =>
        OpenChecked(path, new FileStreamOptions
        {
            Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 1, Options = options,
        });

    internal static FileStream OpenChecked(string path, FileStreamOptions options)
    {
        FileInfo file = new(path);
        RefuseLink(file);
        FileStream stream;
        try
        {
            stream = options.Mode == FileMode.Open ? new FileStream(path, options) : CreatePrivate(path, options);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && file.Exists)
        {
            WindowsLogRights.CheckFile(file);
            throw;
        }

        return Checked(stream, path);
    }

    public void CheckPlace()
    {
        CheckFolder(folder);
        FileInfo file = new(path);
        RefuseLink(file);
        if (!file.Exists || file.Length != Stream.Position)
        {
            throw new LogProblemException("The security log was changed, moved or removed while the website was running. Restart the website.");
        }

        CheckOpened(Stream, path);
    }

    public void Dispose()
    {
        Stream.Dispose();
        only.Dispose();
    }

    private static FileStream Checked(FileStream stream, string path)
    {
        try
        {
            CheckOpened(stream, path);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void CheckFolder(string folder, bool privateRead = true)
    {
        DirectoryInfo found = new(folder);
        RefuseLink(found);
        if (OperatingSystem.IsWindows())
        {
            if (privateRead)
            {
                WindowsLogRights.CheckFolder(found);
            }
        }
        else if (!privateRead && (found.UnixFileMode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0)
        {
            return;
        }
        else if (!found.Exists || found.UnixFileMode != PrivateFolder)
        {
            throw new LogProblemException($"Other people on this computer may open this folder. Run: chmod 700 \"{folder}\"");
        }
    }

    private static void CheckOpened(FileStream stream, string path)
    {
        if (!stream.CanSeek)
        {
            throw new LogProblemException("The security log is not an ordinary file.");
        }

        if (OperatingSystem.IsWindows())
        {
            WindowsLogRights.CheckFile(stream, path);
        }
        else if (File.GetUnixFileMode(stream.SafeFileHandle) != PrivateFile)
        {
            throw new LogProblemException($"Other people on this computer may open this file. Run: chmod 600 \"{stream.Name}\"");
        }
    }

    private static void RefuseLink(FileSystemInfo entry)
    {
        if (entry.LinkTarget is not null)
        {
            throw new LogProblemException("The files and folders of the security log and the live view must not be links.");
        }
    }
}
