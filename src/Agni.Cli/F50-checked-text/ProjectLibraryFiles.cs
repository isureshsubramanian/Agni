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

        string text;
        try
        {
            text = File.ReadAllText(PathFor(project.Path, library));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new LibrarySettings(used.Package, used.Values, null);
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException($"Allow Agni to read {library.SavedName}.");
        }
        catch (IOException)
        {
            throw new IOException($"Check that Agni can read {library.SavedName}, then run agni {library.Section} check.");
        }

        return library.ReadSaved(text) is { } saved
            ? new LibrarySettings(used.Package, used.Values, saved)
            : throw new IOException($"{library.SavedName} is damaged or was changed by hand, so Agni does not use it. Look at who changed it, then run agni {library.Section} check with each program of this folder.");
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
