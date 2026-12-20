namespace Agni.Emit;

public static class DocumentPaths
{
    public const string Root = "/_/";

    public static IReadOnlyDictionary<string, string> Map(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] full = [.. paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal)];
        var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
        if (full.Length == 0)
        {
            return mapped;
        }

        string? common = Path.GetDirectoryName(full[0]);
        foreach (string path in full.Skip(1))
        {
            string folder = Path.GetDirectoryName(path) ?? string.Empty;
            while (common is not null && !IsInside(folder, common))
            {
                common = Path.GetDirectoryName(common);
            }
        }

        foreach (string path in full)
        {
            string relative = common is null ? path.Replace(":", string.Empty, StringComparison.Ordinal) : Path.GetRelativePath(common, path);
            mapped[path] = Root + relative.Replace('\\', '/').TrimStart('/');
        }

        return mapped;
    }

    public static string MapOne(string path, IReadOnlyDictionary<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map[Path.GetFullPath(path)];
    }

    private static bool IsInside(string folder, string common)
    {
        if (string.Equals(folder, common, StringComparison.Ordinal))
        {
            return true;
        }

        string prefix = Path.EndsInDirectorySeparator(common) ? common : common + Path.DirectorySeparatorChar;
        return folder.StartsWith(prefix, StringComparison.Ordinal);
    }
}
