using System.Globalization;
using System.Text.Json;

namespace Agni.Emit;

public sealed record PackageRuntimeAsset(string Source, string PackagePath, string LocalPath, string Kind, string? Rid, string? Locale);

public sealed record PackageRuntimeGroup(string Name, string Version, IReadOnlyList<PackageRuntimeAsset> Assets);

internal static class PackageRuntime
{
    public static bool NeedsCultures(IReadOnlyList<PackageRuntimeGroup> packages) =>
        packages.Any(static package => package.Name.Equals("Microsoft.Data.SqlClient", StringComparison.OrdinalIgnoreCase));

    public static string ManifestName(string programPath) => Path.GetFileNameWithoutExtension(programPath) + ".deps.json";

    public static async Task WriteAsync(string folder, string programPath, TargetProfile profile,
        IReadOnlyList<PackageRuntimeGroup> packages, CancellationToken cancellationToken)
    {
        string library = Path.GetFileName(programPath);
        string app = Path.GetFileNameWithoutExtension(library) + "/1.0.0";
        while (packages.Any(package => string.Equals(package.Name + "/" + package.Version, app, StringComparison.OrdinalIgnoreCase)))
        {
            app += ".0";
        }
        string target = ".NETCoreApp,Version=v" + profile.Major.ToString(CultureInfo.InvariantCulture) + ".0";
        var own = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [library] = new { },
            [AgniCompiler.RuntimeLibraryName] = new { },
        };
        if (profile.IsWeb)
        {
            own.Add(WebLibraries.LibraryName, new { });
        }

        if (File.Exists(Path.Combine(folder, WebLibraries.TestLibraryName)))
        {
            own.Add(WebLibraries.TestLibraryName, new { });
        }

        var entries = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            [app] = new { runtime = own },
        };
        var libraries = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            [app] = Library("project"),
        };

        foreach (PackageRuntimeGroup package in packages)
        {
            string key = package.Name + "/" + package.Version;
            var groups = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>(StringComparer.Ordinal);
            foreach (PackageRuntimeAsset asset in package.Assets)
            {
                string group = asset.Rid is not null ? "runtimeTargets" : asset.Kind == "resource" ? "resources" : asset.Kind;
                if (!groups.TryGetValue(group, out var items))
                {
                    items = new(StringComparer.Ordinal);
                    groups.Add(group, items);
                }

                var metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["localPath"] = asset.LocalPath };
                if (asset.Rid is not null)
                {
                    metadata.Add("rid", asset.Rid);
                    metadata.Add("assetType", asset.Kind);
                }

                if (asset.Locale is not null)
                {
                    metadata.Add("locale", asset.Locale);
                }

                items.Add(asset.PackagePath, metadata);
            }

            entries.Add(key, groups);
            libraries.Add(key, Library("package"));
        }

        var manifest = new
        {
            runtimeTarget = new { name = target, signature = string.Empty },
            targets = new Dictionary<string, object>(StringComparer.Ordinal) { [target] = entries },
            libraries,
        };
        await OutputFiles.WriteAsync(folder, async token =>
        {
            await File.WriteAllTextAsync(Path.Combine(folder, ManifestName(programPath)), JsonSerializer.Serialize(manifest), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static object Library(string type) => new { type, serviceable = false, sha512 = string.Empty };
}
