using Agni.Diagnostics;

namespace Agni.Cli;

internal sealed record PackageSources(string? ConfigFile, string? Ignored, string? Problem)
{
    public const string Variable = "AGNI_NUGET_CONFIG";

    public static PackageSources For(string projectFolder)
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } named)
        {
            return Path.IsPathFullyQualified(named) && File.Exists(named)
                ? new PackageSources(Path.GetFullPath(named), null, null)
                : new PackageSources(null, null, $"{Variable} must be the full path of a file with NuGet settings.");
        }

        return new PackageSources(null, FindBeside(projectFolder), null);
    }

    public static string SearchRoot(string privateFolder)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(home) ? home : privateFolder;
    }

    public string? Unlocked(string package) => Ignored is null ? null
        : $"The project brings its own list of package sources, '{ShownPaths.Slashes(Ignored)}', and Agni does not use it. "
        + $"agni.lock has no entry for '{package}', so Agni cannot tell whether another source has the right package. "
        + $"If you trust that list, set {Variable} to the full path of that file and run the command again.";

    private static string? FindBeside(string projectFolder)
    {
        string home = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        for (string? folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (string.Equals(folder, home, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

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
