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

    public static string Full(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Slashes(Path.GetFullPath(path));
    }
}
