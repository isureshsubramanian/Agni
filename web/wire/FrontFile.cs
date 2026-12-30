using System.ComponentModel;
using System.Diagnostics;

namespace AgniWeb;

internal static class FrontFile
{
    private const UnixFileMode Runnable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public static string Name => OperatingSystem.IsWindows() ? "agniweb-front.exe" : "agniweb-front";

    public static string Find(string programFolder)
    {
        FileInfo file = new(Path.Combine(programFolder, Name));
        if (file.LinkTarget is not null)
        {
            throw new IOException($"{Name} is only a link to another place. Copy the file itself beside the program.");
        }

        if (!file.Exists)
        {
            throw new FileNotFoundException($"{Name} is missing. Copy it beside the program; agniweb build makes it.");
        }

        if (!OperatingSystem.IsWindows() && (file.UnixFileMode & Runnable) == 0)
        {
            throw new IOException($"{Name} may not be run. Allow it with: chmod 755 {Name}");
        }

        return file.FullName;
    }

    public static string Dotnet(string runtimeFolder)
    {
        string? root = Path.TrimEndingDirectorySeparator(runtimeFolder);
        for (int i = 0; i < 3 && root is not null; i++)
        {
            root = Path.GetDirectoryName(root);
        }

        string dotnet = Path.Combine(root ?? "", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return Path.IsPathRooted(dotnet) && File.Exists(dotnet) ? dotnet : throw new FileNotFoundException("The dotnet program of this .NET was not found.");
    }

    public static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new IOException($"{Name} did not start.");
        }
        catch (Win32Exception problem)
        {
            throw new IOException($"{Name} cannot be started ({new Win32Exception(problem.NativeErrorCode).Message}). It must come from the same build as the program and be made for this system.");
        }
    }
}
