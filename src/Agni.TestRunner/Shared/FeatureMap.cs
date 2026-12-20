using System.Text.Json;

namespace Agni.TestRunner;

public sealed record ChangePlan(
    IReadOnlyList<string> FocusedGroups,
    IReadOnlyList<string> SmokeGroups,
    IReadOnlyList<string> UnmappedFiles,
    IReadOnlyList<string>? ChangedGroups = null);

public sealed class FeatureMap
{
    public const string FileName = "feature-map.json";
    private const string AllFeatures = "*";

    private FeatureMap(
        string kernelGroup,
        string kernelFolder,
        IReadOnlyList<string> proofFeatures,
        IReadOnlyDictionary<string, IReadOnlyList<string>> shared)
    {
        KernelGroup = kernelGroup;
        KernelFolder = kernelFolder;
        ProofFeatures = proofFeatures;
        Shared = shared;
    }

    public string KernelGroup { get; }

    public string KernelFolder { get; }

    public IReadOnlyList<string> ProofFeatures { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Shared { get; }

    public static (FeatureMap? Map, IReadOnlyList<string> Problems) Parse(string json)
    {
        var problems = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException broken)
        {
            return (null, [$"{FileName} is not valid JSON: {broken.Message}"]);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, [$"{FileName} must be a JSON object."]);
            }

            string kernelGroup = ReadText(root, "kernelGroup", problems);
            string kernelFolder = ReadText(root, "kernelFolder", problems).TrimEnd('/');
            IReadOnlyList<string> proofFeatures = ReadGroups(root, "proofFeatures", "proofFeatures", allowAll: false, problems);
            var shared = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

            if (!root.TryGetProperty("shared", out JsonElement sharedElement) || sharedElement.ValueKind != JsonValueKind.Object)
            {
                problems.Add("\"shared\" must be an object that maps a file or folder to a list of feature groups.");
            }
            else
            {
                foreach (JsonProperty entry in sharedElement.EnumerateObject())
                {
                    string path = entry.Name.TrimEnd('/');
                    if (path.Length == 0 || path.Contains('\\', StringComparison.Ordinal) || path.StartsWith('/'))
                    {
                        problems.Add($"\"shared\" has the path '{entry.Name}'. Write paths from the repository root with forward slashes.");
                    }
                    else if (!shared.TryAdd(path, ReadGroups(sharedElement, entry.Name, $"shared/{entry.Name}", allowAll: true, problems)))
                    {
                        problems.Add($"\"shared\" lists '{path}' twice.");
                    }
                }
            }

            if (kernelGroup.Length > 0 && !GroupId.IsValid(kernelGroup))
            {
                problems.Add($"\"kernelGroup\" is '{kernelGroup}', which is not a feature group name.");
            }

            return problems.Count > 0
                ? (null, problems)
                : (new FeatureMap(kernelGroup, kernelFolder, proofFeatures, shared), problems);
        }
    }

    public ChangePlan PlanFor(IEnumerable<string> changedFiles, IReadOnlyCollection<string> knownGroups)
    {
        ArgumentNullException.ThrowIfNull(changedFiles);
        ArgumentNullException.ThrowIfNull(knownGroups);
        var focused = new SortedSet<string>(StringComparer.Ordinal);
        var smoke = new SortedSet<string>(StringComparer.Ordinal);
        var unmapped = new List<string>();

        foreach (string raw in changedFiles)
        {
            string file = raw.Replace('\\', '/');
            string? featureFolder = FeatureFolderOf(file);
            if (featureFolder is not null)
            {
                focused.Add(featureFolder);
            }
            else if (IsUnder(file, KernelFolder))
            {
                focused.Add(KernelGroup);
                smoke.UnionWith(ProofFeatures);
            }
            else if (SharedEntryFor(file) is { } features)
            {
                smoke.UnionWith(features.Contains(AllFeatures) ? knownGroups : features);
            }
            else if (IsSource(file))
            {
                unmapped.Add(file);
            }
        }

        string[] changed = [.. focused];
        if (focused.Count > 0 || smoke.Count > 0)
        {
            focused.Add(KernelGroup);
        }

        smoke.ExceptWith(focused);
        return new ChangePlan([.. focused], [.. smoke], unmapped, changed);
    }

    public IReadOnlyList<string> FindUnmapped(string repositoryRoot)
    {
        var unmapped = new List<string>();
        var containers = new List<string>();
        string tests = Path.Combine(repositoryRoot, "tests");
        if (Directory.Exists(tests))
        {
            containers.Add("tests");
        }

        string source = Path.Combine(repositoryRoot, "src");
        if (Directory.Exists(source))
        {
            foreach (string project in Directory.EnumerateDirectories(source))
            {
                containers.Add("src/" + Path.GetFileName(project));
            }
        }

        foreach (string container in containers)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(Path.Combine(repositoryRoot, container)))
            {
                string name = Path.GetFileName(entry);
                if (name is "bin" or "obj" || name.StartsWith('.'))
                {
                    continue;
                }

                string relative = container + "/" + name;
                bool covered = (Directory.Exists(entry) && GroupId.IsValid(name))
                    || IsUnder(relative, KernelFolder)
                    || SharedEntryFor(relative) is not null;
                if (!covered)
                {
                    unmapped.Add(relative);
                }
            }
        }

        unmapped.Sort(StringComparer.Ordinal);
        return unmapped;
    }

    public static string? FindRepositoryRoot(string start)
    {
        for (string? directory = Path.GetFullPath(start); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, FileName)))
            {
                return directory;
            }
        }

        return null;
    }

    private static bool IsSource(string file) =>
        file.StartsWith("src/", StringComparison.Ordinal) || file.StartsWith("tests/", StringComparison.Ordinal);

    private static string? FeatureFolderOf(string file)
    {
        string[] parts = file.Split('/');
        if (parts.Length >= 3 && parts[0] == "tests" && GroupId.IsValid(parts[1]))
        {
            return parts[1];
        }

        if (parts.Length >= 4 && parts[0] == "src" && GroupId.IsValid(parts[2]))
        {
            return parts[2];
        }

        return null;
    }

    private static bool IsUnder(string file, string folder) =>
        folder.Length > 0
        && file.StartsWith(folder, StringComparison.Ordinal)
        && (file.Length == folder.Length || file[folder.Length] == '/');

    private IReadOnlyList<string>? SharedEntryFor(string file)
    {
        string? best = null;
        foreach (string path in Shared.Keys)
        {
            if (IsUnder(file, path) && (best is null || path.Length > best.Length))
            {
                best = path;
            }
        }

        return best is null ? null : Shared[best];
    }

    private static string ReadText(JsonElement parent, string name, List<string> problems)
    {
        if (parent.TryGetProperty(name, out JsonElement element)
            && element.ValueKind == JsonValueKind.String
            && element.GetString() is { Length: > 0 } text)
        {
            return text;
        }

        problems.Add($"\"{name}\" must be a piece of text.");
        return string.Empty;
    }

    private static List<string> ReadGroups(JsonElement parent, string name, string label, bool allowAll, List<string> problems)
    {
        var groups = new List<string>();
        if (!parent.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"\"{label}\" must be a list of feature group names.");
            return groups;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            string? group = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (group is not null && (GroupId.IsValid(group) || (allowAll && group == AllFeatures)))
            {
                groups.Add(group);
            }
            else
            {
                problems.Add($"\"{label}\" holds '{item}', which is not a feature group name.");
            }
        }

        return groups;
    }
}
