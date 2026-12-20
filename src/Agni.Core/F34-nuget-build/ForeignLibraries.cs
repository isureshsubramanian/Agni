using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;

namespace Agni.Core;

public static class ForeignLibraries
{
    private static readonly ConcurrentDictionary<string, string> Paths = new(StringComparer.OrdinalIgnoreCase);

    private static int _hooked;

    public static void Register(IEnumerable<string> libraryPaths)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        foreach (string path in libraryPaths)
        {
            Paths.TryAdd(Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path));
        }

        if (Interlocked.Exchange(ref _hooked, 1) == 0)
        {
            AssemblyLoadContext.Default.Resolving += Resolve;
        }
    }

    public static string? PathOf(string libraryName)
    {
        ArgumentNullException.ThrowIfNull(libraryName);
        return Paths.GetValueOrDefault(libraryName);
    }

    private static Assembly? Resolve(AssemblyLoadContext context, AssemblyName name) =>
        name.Name is { } simple && Paths.TryGetValue(simple, out string? path) && File.Exists(path)
            ? context.LoadFromAssemblyPath(path)
            : null;
}
