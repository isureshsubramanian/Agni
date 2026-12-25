using System.Security.Cryptography;

namespace Agni.Web;

internal sealed class StoreFolder
{
    private const string UnfinishedName = "unfinished";
    private readonly string root;
    private readonly string unfinished;

    internal StoreFolder(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        unfinished = Path.Combine(this.root, UnfinishedName);
        CreatePrivate(this.root);
        CreatePrivate(unfinished);
        RequireRealFolders();
        RemoveAbandoned();
    }

    internal UnfinishedFile CreateUnfinished()
    {
        RequireRealFolders();
        return new UnfinishedFile(Path.Combine(unfinished, RandomName()));
    }

    internal string Publish(UnfinishedFile file, string extension)
    {
        RequireRealFolders();
        string name = RandomName() + extension;
        File.Move(file.Path, Path.Combine(root, name), overwrite: false);
        return name;
    }

    internal FileStream? Open(string name)
    {
        if (!FileName.IsSafe(name) || IsLink(root))
        {
            return null;
        }

        string path = Path.Combine(root, name);
        return OperatingSystem.IsWindows() ? WindowsFile.OpenWithoutLinks(path) : UnixFile.OpenWithoutLinks(path);
    }

    internal void Remove(string name)
    {
        RequireRealFolders();
        if (!FileName.IsSafe(name))
        {
            return;
        }

        string path = Path.Combine(root, name);
        if (!Directory.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string RandomName() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private static bool IsLink(string folder) => new DirectoryInfo(folder).LinkTarget is not null;

    private static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private void RequireRealFolders()
    {
        if (IsLink(root) || IsLink(unfinished))
        {
            throw new IOException("The file store folder is a link.");
        }
    }

    private void RemoveAbandoned()
    {
        foreach (string path in Directory.EnumerateFiles(unfinished))
        {
            try
            {
                using var abandoned = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1,
                    FileOptions.DeleteOnClose);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }
    }
}
