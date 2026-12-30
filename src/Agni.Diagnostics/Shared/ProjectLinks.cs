namespace Agni.Diagnostics;

public static class ProjectLinks
{
    public static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    public static void Refuse(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        foreach (string path in new[] { Path.GetDirectoryName(file) ?? file, file })
        {
            if (IsLink(path))
            {
                throw new FileWriteException(path,
                    $"'{ShownPaths.Slashes(path)}' is a link to another place, and Agni writes only inside the project. Remove the link and run the command again");
            }
        }
    }
}
