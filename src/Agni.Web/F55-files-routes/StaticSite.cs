using System.Reflection;
using Agni.Runtime;

namespace Agni.Web;

internal static class StaticSite
{
    public const string MethodName = "StaticTable";

    public static IReadOnlyList<StaticFile> FilesOf(Type entry)
    {
        if (entry.GetMethod(MethodName, BindingFlags.Public | BindingFlags.Static) is not { } method)
        {
            return [];
        }

        string program = entry.Assembly.Location;
        string folder = Path.Combine(
            program.Length == 0 ? AppContext.BaseDirectory : Path.GetDirectoryName(Path.GetFullPath(program))!,
            (program.Length == 0 ? entry.Assembly.GetName().Name : Path.GetFileNameWithoutExtension(program)) + WebStaticTable.FolderEnd);
        WebStaticTable table = WebStaticTable.Read((string)method.Invoke(null, null)!);
        return [.. table.Lines.SelectMany(line => line.Files.Select(file => new StaticFile(
            file.Address,
            Path.Combine(folder, file.Hash),
            file.ContentType)
        {
            Length = file.Length,
            Hash = file.Hash,
            Parts = file.Parts,
            Access = CompiledRoutes.Access(line.Access),
            Folder = folder,
        }))];
    }

    public static bool NeedsFiles(IEnumerable<WebRoute> routes) =>
        routes.Any(static route => route.Compiled?.Inputs.Any(static input => input.Source == WebInputSource.Service && string.Equals(input.Key, RouteParts.FilesKey, StringComparison.Ordinal)) == true);

    public static bool NeedsFiles(Type? entry)
    {
        if (entry?.GetMethod("RouteTable", BindingFlags.Public | BindingFlags.Static) is not { } method)
        {
            return false;
        }

        return WebRouteTable.Read((string)method.Invoke(null, null)!).Routes
            .Any(static route => route.Inputs.Any(static input => input.Source == WebInputSource.Service && string.Equals(input.Key, RouteParts.FilesKey, StringComparison.Ordinal)));
    }

    public static WebServerSettings Prepare(WebServerSettings used, IReadOnlyList<WebRoute> routes, IReadOnlyList<StaticFile> files)
    {
        if (NeedsFiles(routes))
        {
            if (used.FilesFolder is null)
            {
                throw new InvalidOperationException("A route of this program asks for files: Files, so the server needs the files folder WEB_FILES.");
            }

            FileRoutes.Use(used.FilesFolder);
        }

        return files.Count == 0 ? used : used.WithFiles(files);
    }
}
