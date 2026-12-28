namespace AgniWatch;

internal sealed class LogFile : IDisposable
{
    private const string Name = "security.log";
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

    public FileStream Stream { get; }

    public static LogFile Open(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, PrivateFolder);
        }

        CheckFolder(folder);
        FileStream only = OpenPrivate(Path.Combine(folder, LockName), FileShare.None);
        try
        {
            string path = Path.Combine(folder, Name);
            FileStream stream = OpenPrivate(path, FileShare.Read);
            return new LogFile(folder, path, only, stream);
        }
        catch
        {
            only.Dispose();
            throw;
        }
    }

    private static FileStream OpenPrivate(string path, FileShare share)
    {
        RefuseLink(new FileInfo(path));
        FileStreamOptions options = new() { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = share, BufferSize = 1 };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFile;
        }

        return Checked(new FileStream(path, options));
    }

    public static FileStream OpenRead(string path)
    {
        RefuseLink(new FileInfo(path));
        return Checked(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1));
    }

    public void CheckPlace()
    {
        CheckFolder(folder);
        FileInfo file = new(path);
        RefuseLink(file);
        if (!file.Exists || file.Length != Stream.Position)
        {
            throw new IOException("The security log or its folder changed.");
        }

        CheckOpened(Stream);
    }

    public void Dispose()
    {
        Stream.Dispose();
        only.Dispose();
    }

    private static FileStream Checked(FileStream stream)
    {
        try
        {
            CheckOpened(stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void CheckFolder(string folder)
    {
        DirectoryInfo found = new(folder);
        RefuseLink(found);
        if (!found.Exists || (!OperatingSystem.IsWindows() && found.UnixFileMode != PrivateFolder))
        {
            throw new IOException("The folder of the security log is not private.");
        }
    }

    private static void CheckOpened(FileStream stream)
    {
        if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(stream.SafeFileHandle) != PrivateFile)
        {
            throw new IOException("The security log is not private.");
        }
    }

    private static void RefuseLink(FileSystemInfo entry)
    {
        if (entry.LinkTarget is not null)
        {
            throw new IOException("The security log must not be a link.");
        }
    }
}
