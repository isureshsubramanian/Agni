using Agni.Semantics;

namespace Agni.Cli;

public static class ProjectLibraryFiles
{
    public static LibrarySettings? Load(ProjectFile? project)
    {
        if (project?.Library is not { } used || ProjectLibrary.Find(used.Package) is not { } library)
        {
            return null;
        }

        string? saved = null;
        try
        {
            saved = library.ReadSaved(File.ReadAllText(PathFor(project.Path, library)))
                ?? throw new IOException($"Run agni {library.Section} check to rebuild {library.SavedName}.");
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException($"Allow Agni to read {library.SavedName}.");
        }
        catch (IOException)
        {
            throw new IOException($"Check that Agni can read {library.SavedName}, then run agni {library.Section} check.");
        }

        return new LibrarySettings(used.Package, used.Values, saved);
    }

    public static string PathFor(string projectPath, ProjectLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, library.SavedName);
    }

    public static IReadOnlyList<string> ListedPackages(ProjectFile? project) =>
        project?.Library is { } library
            ? [.. library.Packages.Select(name => project.Packages.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Name).OfType<string>()]
            : [];
}
