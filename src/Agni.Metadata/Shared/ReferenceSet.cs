using System.Reflection.Metadata;

namespace Agni.Metadata;

public sealed record TypeLocation(LibraryFile Library, TypeDefinitionHandle Handle, TypeKey Key)
{
    public override string ToString() => $"{Key.FullName} in {Library.Name}";
}

public sealed class ReferenceSet : IDisposable
{
    private const int MaxForwarderHopsBeforeAssumingALoop = 16;

    private readonly List<LibraryFile> _libraries;
    private readonly Dictionary<string, LibraryFile> _byAssemblyName;
    private readonly Dictionary<TypeKey, List<TypeLocation>> _types = [];

    internal ReferenceSet(string folder, List<LibraryFile> libraries, List<string> skipped)
    {
        Folder = folder;
        _libraries = libraries;
        Skipped = skipped;
        _byAssemblyName = new Dictionary<string, LibraryFile>(StringComparer.OrdinalIgnoreCase);
        foreach (LibraryFile library in libraries)
        {
            _byAssemblyName.TryAdd(library.Name, library);
            foreach ((TypeKey key, TypeDefinitionHandle handle) in library.PublicTypes)
            {
                if (!_types.TryGetValue(key, out List<TypeLocation>? list))
                {
                    list = [];
                    _types.Add(key, list);
                }

                list.Add(new TypeLocation(library, handle, key));
            }
        }
    }

    public string Folder { get; }

    public IReadOnlyList<LibraryFile> Libraries => _libraries;

    public IReadOnlyList<string> Skipped { get; }

    public int TypeCount => _types.Count;

    public static async Task<ReferenceSet> OpenAsync(string folder, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"The reference library folder '{folder}' does not exist.");
        }

        string[] files = Directory.GetFiles(folder, "*.dll");
        Array.Sort(files, StringComparer.Ordinal);
        var libraries = new List<LibraryFile>(files.Length);
        var skipped = new List<string>();
        try
        {
            foreach (string file in files)
            {
                byte[] bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
                LibraryFile? library = LibraryFile.FromBytes(file, bytes, out string? problem);
                if (library is null)
                {
                    skipped.Add(problem ?? file);
                }
                else
                {
                    libraries.Add(library);
                }
            }
        }
        catch
        {
            foreach (LibraryFile library in libraries)
            {
                library.Dispose();
            }

            throw;
        }

        return new ReferenceSet(folder, libraries, skipped);
    }

    public LibraryFile? Library(string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        return _byAssemblyName.GetValueOrDefault(assemblyName);
    }

    public IReadOnlyList<TypeLocation> FindTypes(TypeKey key) =>
        _types.TryGetValue(key, out List<TypeLocation>? list) ? list : [];

    public TypeLocation? FindType(TypeKey key) => FindTypes(key) is [TypeLocation first, ..] ? first : null;

    public TypeLocation? Resolve(string assemblyName, TypeKey key)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        string current = assemblyName;
        for (int hop = 0; hop < MaxForwarderHopsBeforeAssumingALoop; hop++)
        {
            LibraryFile? library = Library(current);
            if (library is null)
            {
                return null;
            }

            if (library.PublicTypes.TryGetValue(key, out TypeDefinitionHandle handle))
            {
                return new TypeLocation(library, handle, key);
            }

            if (ForwardingAssembly(library, key) is not { } next)
            {
                return null;
            }

            current = next;
        }

        return null;
    }

    internal static string? ForwardingAssembly(LibraryFile library, TypeKey key)
    {
        string name = key.Name;
        while (true)
        {
            if (library.Forwarders.TryGetValue(new TypeKey(key.Namespace, name), out string? next))
            {
                return next;
            }

            int separator = name.LastIndexOf('+');
            if (separator < 0)
            {
                return null;
            }

            name = name[..separator];
        }
    }

    public IReadOnlyList<TypeKey> SimilarTypes(TypeKey key)
    {
        string wanted = WithoutGenericArity(key.Name ?? string.Empty);
        var found = new List<TypeKey>();
        foreach (TypeKey candidate in _types.Keys)
        {
            if (candidate != key && string.Equals(WithoutGenericArity(candidate.Name), wanted, StringComparison.OrdinalIgnoreCase))
            {
                found.Add(candidate);
            }
        }

        found.Sort(static (a, b) => string.CompareOrdinal(a.FullName, b.FullName));
        return found;
    }

    public void Dispose()
    {
        foreach (LibraryFile library in _libraries)
        {
            library.Dispose();
        }
    }

    public static string WithoutGenericArity(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int tick = name.IndexOf('`', StringComparison.Ordinal);
        return tick < 0 ? name : name[..tick];
    }
}
