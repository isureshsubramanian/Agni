using System.Text;
using System.Text.Json;

namespace AgniWeb.Tool;

internal static class PackageAssets
{
    private const string Unreadable = "The package restore record is missing or invalid. Check the project with agni before building.";
    private const string Mismatch = "The restored packages do not match agni.lock. Review the package list and restore again.";
    private const string BuildCode = "A restored package contains build code. Use packages without build instructions or analyzers.";

    internal static async Task CheckAsync(string project, IReadOnlyList<PackagePart> packages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.Combine(project, ".agni", "restore", "obj", "project.assets.json");
        try
        {
            byte[] bytes = await PackageInventory.ReadRecordAsync(path, Unreadable, privateFile: false, cancellationToken).ConfigureAwait(false);
            int start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
            using JsonDocument document = JsonDocument.Parse(bytes.AsMemory(start), new JsonDocumentOptions { AllowDuplicateProperties = false });
            JsonElement targets = document.RootElement.GetProperty("targets");
            if (targets.GetPropertyCount() != 1)
            {
                throw new NotBuiltException(Mismatch);
            }

            var expected = packages.ToDictionary(static part => part.Name + "/" + part.Version, StringComparer.Ordinal);
            CheckEntries(targets.GetProperty("net11.0"), expected, libraries: false, cancellationToken);
            CheckEntries(document.RootElement.GetProperty("libraries"), expected, libraries: true, cancellationToken);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new NotBuiltException(Unreadable, problem);
        }
    }

    private static void CheckEntries(JsonElement entries, Dictionary<string, PackagePart> expected, bool libraries, CancellationToken cancellationToken)
    {
        if (entries.GetPropertyCount() != expected.Count)
        {
            throw new NotBuiltException(Mismatch);
        }

        foreach (JsonProperty entry in entries.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!expected.TryGetValue(entry.Name, out PackagePart? part) || entry.Value.GetProperty("type").GetString() != "package")
            {
                throw new NotBuiltException(Mismatch);
            }

            if (libraries)
            {
                if ("sha512-" + entry.Value.GetProperty("sha512").GetString() != part.Content)
                {
                    throw new NotBuiltException(Mismatch);
                }

                foreach (JsonElement item in entry.Value.GetProperty("files").EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string file = item.GetString() ?? throw new NotBuiltException(Unreadable);
                    int slash = file.AsSpan().IndexOfAny('/', '\\');
                    if (slash > 0)
                    {
                        CheckFile(file.AsSpan(0, slash), file);
                    }
                }
            }
            else
            {
                CheckGroups(entry.Value, cancellationToken);
            }
        }
    }

    private static void CheckGroups(JsonElement package, CancellationToken cancellationToken)
    {
        foreach (JsonProperty group in package.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = group.Name;
            if (!BuildGroup(name) && !name.Equals("analyzers", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (JsonProperty file in group.Value.EnumerateObject())
            {
                cancellationToken.ThrowIfCancellationRequested();
                CheckFile(name, file.Name);
            }
        }
    }

    private static bool BuildGroup(ReadOnlySpan<char> name) =>
        name.Equals("build", StringComparison.OrdinalIgnoreCase)
        || name.Equals("buildMultiTargeting", StringComparison.OrdinalIgnoreCase)
        || name.Equals("buildTransitive", StringComparison.OrdinalIgnoreCase);

    private static void CheckFile(ReadOnlySpan<char> group, string file)
    {
        if ((BuildGroup(group) && (file.EndsWith(".props", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)))
            || (group.Equals("analyzers", StringComparison.OrdinalIgnoreCase) && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            throw new NotBuiltException(BuildCode);
        }
    }
}
