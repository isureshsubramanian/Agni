using System.Xml.Linq;
using Agni.Diagnostics;

namespace Agni.Cli;

internal sealed record PackageSources(string? ConfigFile, string? Ignored, string? Problem)
{
    public const string Variable = "AGNI_NUGET_CONFIG";

    private static StringComparison PathComparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static PackageSources For(string projectFolder)
    {
        string? beside = FindBeside(projectFolder);
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } named)
        {
            if (!Path.IsPathFullyQualified(named) || !File.Exists(named))
            {
                return new PackageSources(null, null, $"{Variable} must be the full path of a file with NuGet settings.");
            }

            bool same = beside is null || string.Equals(Real(beside), Real(named), PathComparison);
            return new PackageSources(Path.GetFullPath(named), same ? null : beside, null);
        }

        return HomeIsInside(projectFolder)
            ? new PackageSources(null, null, "The home folder is inside the project, so settings that came with the project would count as yours. "
                + $"Use a home folder outside the project, or set {Variable} to the full path of a file with NuGet settings that you trust.")
            : new PackageSources(null, beside, null);
    }

    public XElement Property(string privateFolder) => ConfigFile is not null
        ? new XElement("RestoreConfigFile", NativeProject.Escape(ConfigFile))
        : new XElement("RestoreRootConfigDirectory", NativeProject.Escape(Path.GetPathRoot(privateFolder)!));

    public string? Unlocked(string package) => Ignored is null ? null
        : $"The project brings its own list of package sources, '{ShownPaths.Slashes(Ignored)}', and Agni does not use it. "
        + $"agni.lock has no entry for '{package}', so Agni cannot tell whether another source has the right package. "
        + $"If you trust that list, set {Variable} to the full path of that file and run the command again; Agni then uses that file alone. "
        + "If you do not need the file, remove it.";

    private static bool HomeIsInside(string projectFolder)
    {
        string project = Real(projectFolder);
        string start = Path.EndsInDirectorySeparator(project) ? project : project + Path.DirectorySeparatorChar;
        string?[] homes =
        [
            Environment.GetEnvironmentVariable("DOTNET_CLI_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) : null,
        ];
        return homes.Where(static home => !string.IsNullOrEmpty(home)).Select(static home => Real(home!))
            .Any(home => string.Equals(home, project, PathComparison) || home.StartsWith(start, PathComparison));
    }

    private static string Real(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        try
        {
            return FilePaths.Resolve(full);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }

    private static string? FindBeside(string projectFolder)
    {
        for (string? folder = Path.GetFullPath(projectFolder); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            try
            {
                if (Directory.EnumerateFiles(folder, "nuget.config", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 })
                    .FirstOrDefault() is { } found)
                {
                    return found;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }

        return null;
    }
}
