using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AgniWeb;

public sealed class PrivateFolder : IDisposable
{
    private const string MarkName = "in-use";
    private const int Tries = 5;
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly FileStream mark;

    private PrivateFolder(string place, FileStream mark)
    {
        Place = place;
        this.mark = mark;
    }

    public string Place { get; }

    public static PrivateFolder Create(string prefix)
    {
        for (int i = 1; ; i++)
        {
            string place = Make(prefix);
            try
            {
                return new PrivateFolder(place, new FileStream(Path.Combine(place, MarkName), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            }
            catch (IOException) when (i < Tries)
            {
                continue;
            }
        }
    }

    public static FileStream? Use(string place)
    {
        string mark = Path.Combine(place, MarkName);
        return File.Exists(mark) ? new FileStream(mark, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
    }

    public void RemoveLeftOver(string prefix)
    {
        if (!MarksHold())
        {
            return;
        }

        try
        {
            foreach (string place in Directory.GetDirectories(Path.GetTempPath(), prefix + "*").Where(IsOurs))
            {
                RemoveUnused(place);
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Temporary folders of earlier runs could not be looked for.");
        }
    }

    public void Dispose()
    {
        mark.Dispose();
        Remove(Place);
    }

    private static string Make(string prefix)
    {
        if (OperatingSystem.IsWindows())
        {
            return MakeOnWindows(prefix);
        }

        string place = Directory.CreateTempSubdirectory(prefix).FullName;
        if (File.GetUnixFileMode(place) != OwnerOnly)
        {
            throw new IOException("The private folder is open to others.");
        }

        return place;
    }

    [SupportedOSPlatform("windows")]
    private static string MakeOnWindows(string prefix)
    {
        using WindowsIdentity self = WindowsIdentity.GetCurrent();
        SecurityIdentifier user = self.User ?? throw new IOException("The user of this program is not known.");
        DirectorySecurity onlyUser = new();
        onlyUser.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        onlyUser.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        DirectoryInfo place = new(Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..12]));
        if (place.Exists)
        {
            throw new IOException("The private folder exists already.");
        }

        place.Create(onlyUser);
        return place.FullName;
    }

    private static bool IsOurs(string place)
    {
        DirectoryInfo folder = new(place);
        return folder.LinkTarget is null && (OperatingSystem.IsWindows() || folder.UnixFileMode == OwnerOnly);
    }

    private static void RemoveUnused(string place)
    {
        try
        {
            using FileStream alone = new(Path.Combine(place, MarkName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return;
        }

        Remove(place);
    }

    private static void Remove(string place)
    {
        try
        {
            Directory.Delete(place, recursive: true);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            if (Directory.Exists(place))
            {
                Console.Error.WriteLine($"A temporary folder could not be removed: {place}");
            }
        }
    }

    private bool MarksHold()
    {
        try
        {
            using FileStream second = new(Path.Combine(Place, MarkName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
