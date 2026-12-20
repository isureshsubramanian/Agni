namespace Agni.Metadata;

public sealed record LibraryPaths(string ReferencePackFolder, IReadOnlyList<string> ExtraLibraries);

public sealed record ReferenceSetBuildResult(ReferenceSet? References, IReadOnlyList<string> Problems)
{
    public bool Succeeded => References is not null;
}

public static class ReferenceSets
{
    public static ReferenceSetBuildResult Build(LibraryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(paths.ReferencePackFolder);
        ArgumentNullException.ThrowIfNull(paths.ExtraLibraries);
        var libraries = new Dictionary<string, LibraryFile>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        var problems = new List<string>();
        bool transferred = false;

        try
        {
            string[] packFiles = Directory.GetFiles(paths.ReferencePackFolder, "*.dll");
            Array.Sort(packFiles, StringComparer.Ordinal);
            foreach (string file in packFiles)
            {
                AddLibrary(file, libraries, skipped, problems);
            }

            foreach (string file in paths.ExtraLibraries)
            {
                if (string.Equals(Path.GetExtension(file), ".dll", StringComparison.OrdinalIgnoreCase))
                {
                    AddLibrary(file, libraries, problems, problems);
                }
                else
                {
                    problems.Add($"'{file}' is not a .dll path.");
                }
            }

            if (problems.Count > 0)
            {
                return new ReferenceSetBuildResult(null, problems.AsReadOnly());
            }

            var references = new ReferenceSet(paths.ReferencePackFolder, [.. libraries.Values], skipped);
            transferred = true;
            return new ReferenceSetBuildResult(references, []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add(exception.Message);
            return new ReferenceSetBuildResult(null, problems.AsReadOnly());
        }
        finally
        {
            if (!transferred)
            {
                foreach (LibraryFile library in libraries.Values)
                {
                    library.Dispose();
                }
            }
        }
    }

    private static void AddLibrary(
        string path,
        Dictionary<string, LibraryFile> libraries,
        List<string> unreadable,
        List<string> conflicts)
    {
        LibraryFile? library = LibraryFile.FromBytes(path, File.ReadAllBytes(path), out string? problem);
        if (library is null)
        {
            unreadable.Add(problem ?? path);
            return;
        }

        if (libraries.TryAdd(library.Name, library))
        {
            return;
        }

        using (library)
        {
            LibraryFile existing = libraries[library.Name];
            if (existing.Version != library.Version)
            {
                conflicts.Add($"Library '{library.Name}' has conflicting versions {existing.Version} ('{existing.Path}') and {library.Version} ('{path}').");
            }
        }
    }
}
