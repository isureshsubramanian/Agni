using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Agni.Core;

public static class ForeignLibraries
{
    private static readonly ConcurrentDictionary<string, string> Paths = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, string> NativePaths = new(StringComparer.OrdinalIgnoreCase);

    private static int _hooked;

    public static void Register(IEnumerable<string> libraryPaths, IEnumerable<string>? nativePaths = null)
    {
        ArgumentNullException.ThrowIfNull(libraryPaths);
        foreach (string path in nativePaths ?? [])
        {
            NativePaths.TryAdd(NativeName(Path.GetFileName(path)), Path.GetFullPath(path));
        }

        foreach (string path in libraryPaths)
        {
            Paths.TryAdd(Path.GetFileNameWithoutExtension(path), Path.GetFullPath(path));
        }

        if (Interlocked.Exchange(ref _hooked, 1) == 0)
        {
            AssemblyLoadContext.Default.Resolving += Resolve;
            AssemblyLoadContext.Default.ResolvingUnmanagedDll += ResolveNative;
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

    private static nint ResolveNative(Assembly library, string name) =>
        NativePaths.TryGetValue(NativeName(name), out string? path) && NativeLibrary.TryLoad(path, out nint handle) ? handle : 0;

    private static string NativeName(string file)
    {
        string name = file.StartsWith("lib", StringComparison.Ordinal) ? file[3..] : file;
        foreach (string ending in new[] { ".dll", ".so", ".dylib" })
        {
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^ending.Length];
            }
        }

        return name;
    }
}
