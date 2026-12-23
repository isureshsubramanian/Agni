namespace Agni.Diagnostics;

public static class ShownPaths
{
    public static string Slashes(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Path.DirectorySeparatorChar == '/' ? path : path.Replace(Path.DirectorySeparatorChar, '/');
    }

    public static string Relative(string path) => Relative(Environment.CurrentDirectory, path);

    public static string Relative(string folder, string path)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(path);
        return Slashes(Path.GetRelativePath(folder, path));
    }

    public static string FromEntry(string entry, string path)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(path);
        return path == entry || !Path.IsPathFullyQualified(path)
            ? Slashes(path)
            : Relative(Path.GetDirectoryName(Path.GetFullPath(entry))!, path);
    }

    public static string Full(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Slashes(Path.GetFullPath(path));
    }

    public const string ProjectFileName = "agni.toml";

    public static string ProjectFolder(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        string folder = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? Path.GetFullPath(".");
        for (string? current = folder; current is not null; current = Path.GetDirectoryName(current))
        {
            if (File.Exists(Path.Combine(current, ProjectFileName)))
            {
                return current;
            }
        }

        return folder;
    }

    public static string Diagnostic(string path)
    {
        string relative = Relative(Environment.CurrentDirectory, ExistingPath(path));
        return Path.IsPathRooted(relative) ? Source(path) : relative;
    }

    public static string AsGiven(string given, string existing)
    {
        ArgumentNullException.ThrowIfNull(given);
        ArgumentNullException.ThrowIfNull(existing);
        if (Path.IsPathRooted(given))
        {
            return existing;
        }

        string relative = Path.GetRelativePath(Environment.CurrentDirectory, existing);
        return Path.IsPathRooted(relative) ? existing : relative;
    }

    public static string ExistingPath(string path)
    {
        string full = WithoutDevicePrefix(Path.GetFullPath(path));
        if (!OperatingSystem.IsWindows() || !File.Exists(full))
        {
            return full;
        }

        string root = Path.GetPathRoot(full)!;
        string current = root;
        try
        {
            foreach (string part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var entries = Directory.EnumerateFileSystemEntries(current, part,
                    new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 });
                string[] matches = [.. entries.Where(entry => string.Equals(Path.GetFileName(entry), part, StringComparison.OrdinalIgnoreCase))];
                current = matches.FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), part, StringComparison.Ordinal))
                    ?? (matches is [var match] ? match : Path.Combine(current, part));
            }

            return current;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }

    private static string WithoutDevicePrefix(string full)
    {
        const string Device = @"\\?\";
        const string DeviceShare = @"\\?\UNC\";
        if (!OperatingSystem.IsWindows() || !full.StartsWith(Device, StringComparison.Ordinal))
        {
            return full;
        }

        if (full.StartsWith(DeviceShare, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + full[DeviceShare.Length..];
        }

        return full.Length > Device.Length + 2 && char.IsAsciiLetter(full[Device.Length]) && full[Device.Length + 1] == ':' && full[Device.Length + 2] == '\\'
            ? full[Device.Length..]
            : full;
    }

    public static string Source(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        if (!filePath.EndsWith(".agni", StringComparison.OrdinalIgnoreCase))
        {
            return Slashes(filePath);
        }

        if (!File.Exists(filePath))
        {
            return Path.IsPathRooted(filePath) ? Path.GetFileName(filePath) : filePath.Replace('\\', '/');
        }

        string full = ExistingPath(filePath);
        string relative = Path.GetRelativePath(ProjectFolder(full), full);
        if (Path.IsPathRooted(relative))
        {
            relative = Path.GetFileName(full);
        }

        return relative.Replace('\\', '/');
    }
}
