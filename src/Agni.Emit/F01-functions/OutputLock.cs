using System.Diagnostics;
using Agni.Diagnostics;

namespace Agni.Emit;

public static class OutputLock
{
    private const int SharingViolation = 32;
    private const int LockViolation = 33;
    private const int LinuxWouldBlock = 11;
    private const int AppleWouldBlock = 35;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(10);

    public static string PathFor(string outputFolder) => PathBeside(ResolveOutputFolder(outputFolder));

    internal static string PathBeside(string resolvedFolder)
    {
        string parent = Path.GetDirectoryName(resolvedFolder) ?? resolvedFolder;
        return Path.Combine(parent, ".agni", Path.GetFileName(resolvedFolder) + ".lock");
    }

    internal static string ResolveOutputFolder(string outputFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFolder);
        try
        {
            return ResolveFolder(Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder)), 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw FileWriteException.From(outputFolder, exception);
        }
    }

    private static string ResolveFolder(string path, int links)
    {
        string? parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return path;
        }

        string resolved = Path.Combine(ResolveFolder(parent, links), Path.GetFileName(path));
        var folder = new DirectoryInfo(resolved);
        if (folder.LinkTarget is not { } link)
        {
            return resolved;
        }

        if (links >= 40)
        {
            throw new IOException("too many symbolic links in the output path");
        }

        bool named = false;
        foreach (string part in link.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".." && named)
            {
                throw new IOException("an output symbolic link contains '..' after a directory name. Use a direct link to the output folder");
            }

            named |= part is not ("." or "..");
        }

        FileSystemInfo target = folder.ResolveLinkTarget(returnFinalTarget: false)
            ?? throw new IOException("could not resolve a symbolic link in the output path");
        return ResolveFolder(Path.TrimEndingDirectorySeparator(target.FullName), links + 1);
    }

    public static async Task<IDisposable> TakeAsync(string lockPath, Action? waiting, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        ProjectLinks.Refuse(lockPath);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw FileWriteException.From(lockPath, exception);
        }

        Stopwatch watch = Stopwatch.StartNew();
        bool told = false;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var handle = Open(lockPath);
                try
                {
                    RequireExclusion(lockPath);
                    return handle;
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            catch (IOException busy) when (busy is not FileWriteException && IsBusy(busy))
            {
                if (watch.Elapsed >= LongestWait)
                {
                    throw new FileWriteException(
                        lockPath,
                        $"another agni build has been writing the same output folder for more than {LongestWait.TotalMinutes:0} minutes",
                        busy);
                }

                if (!told)
                {
                    told = true;
                    waiting?.Invoke();
                }

                await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw FileWriteException.From(lockPath, exception);
            }
        }
    }

    private static FileStream Open(string lockPath) =>
        new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);

    private static void RequireExclusion(string lockPath)
    {
        try
        {
            using FileStream probe = Open(lockPath);
        }
        catch (IOException exception) when (IsBusy(exception))
        {
            return;
        }

        throw new FileWriteException(lockPath, "exclusive file locking is unavailable");
    }

    private static bool IsBusy(IOException exception) => OperatingSystem.IsWindows()
        ? (exception.HResult & 0xFFFF) is SharingViolation or LockViolation
        : exception.HResult == (OperatingSystem.IsLinux() ? LinuxWouldBlock : AppleWouldBlock);
}
