using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Agni.Emit;

namespace Agni.Cli;

internal static class WebFrameworkFiles
{
    private static readonly Lazy<string?> Folder = new(Find);

    private static int _listening;

    public static bool Ready()
    {
        if (Folder.Value is null)
        {
            return AppDomain.CurrentDomain.GetAssemblies().Any(static loaded => loaded.GetName().Name == "Microsoft.AspNetCore.Server.Kestrel.Core");
        }

        if (Interlocked.Exchange(ref _listening, 1) == 0)
        {
            AssemblyLoadContext.Default.Resolving += Load;
        }

        return true;
    }

    private static Assembly? Load(AssemblyLoadContext context, AssemblyName name)
    {
        string? file = Folder.Value is { } folder && name.Name is { Length: > 0 } simple ? Path.Combine(folder, simple + ".dll") : null;
        return file is not null && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
    }

    private static string? Find()
    {
        string runtime = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? shared = Path.GetDirectoryName(Path.GetDirectoryName(runtime));
        string? version = Path.GetFileName(runtime);
        if (shared is null || version is null || !Version.TryParse(version, out Version? running))
        {
            return null;
        }

        string web = Path.Combine(shared, TargetProfile.WebFrameworkName);
        if (!Directory.Exists(web))
        {
            return null;
        }

        return Directory.EnumerateDirectories(web)
            .Select(static folder => (Folder: folder, Version: Version.TryParse(Path.GetFileName(folder), out Version? found) ? found : null))
            .Where(found => found.Version is not null && found.Version.Major == running.Major && File.Exists(Path.Combine(found.Folder, TargetProfile.WebFrameworkName + ".deps.json")))
            .OrderByDescending(static found => found.Version)
            .Select(static found => found.Folder)
            .FirstOrDefault();
    }
}
