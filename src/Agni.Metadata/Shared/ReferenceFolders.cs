using System.Globalization;

namespace Agni.Metadata;

public sealed record ReferenceFolderResult(string? Folder, string? Problem)
{
    public bool Found => Folder is not null;
}

public static class ReferenceFolders
{
    private const string PackName = "Microsoft.NETCore.App.Ref";

    public static ReferenceFolderResult Locate(string dotnetRoot, string target)
    {
        IReadOnlyList<string> problems = CheckInputs(dotnetRoot, target);
        if (problems.Count > 0)
        {
            return new ReferenceFolderResult(null, string.Join(" ", problems));
        }

        (int major, int minor) = ParseTarget(target)!.Value;
        string packs = Path.Combine(dotnetRoot, "packs", PackName);
        if (!Directory.Exists(packs))
        {
            return new ReferenceFolderResult(
                null,
                $"The .NET folder '{dotnetRoot}' has no reference libraries at all (the folder '{packs}' is missing). Install a .NET SDK.");
        }

        string prefix = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.");
        var candidates = new List<(PackVersion Version, string Folder)>();
        var installed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string versionFolder in Directory.EnumerateDirectories(packs))
        {
            string versionName = Path.GetFileName(versionFolder);
            PackVersion? version = PackVersion.Parse(versionName);
            if (version is null)
            {
                continue;
            }

            string refRoot = Path.Combine(versionFolder, "ref");
            if (Directory.Exists(refRoot))
            {
                foreach (string targetFolder in Directory.EnumerateDirectories(refRoot))
                {
                    installed.Add(Path.GetFileName(targetFolder));
                }
            }

            string folder = Path.Combine(refRoot, target);
            if (versionName.StartsWith(prefix, StringComparison.Ordinal) && Directory.Exists(folder))
            {
                candidates.Add((version.Value, folder));
            }
        }

        if (candidates.Count == 0)
        {
            string have = installed.Count == 0 ? "none" : string.Join(", ", installed);
            return new ReferenceFolderResult(
                null,
                $"No reference libraries for {target} were found in '{packs}'. Targets installed: {have}. Install the .NET SDK for {target}, or choose an installed target.");
        }

        candidates.Sort(static (a, b) => b.Version.CompareTo(a.Version));
        return new ReferenceFolderResult(candidates[0].Folder, null);
    }

    public static IReadOnlyList<string> CheckInputs(string? dotnetRoot, string? target)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(dotnetRoot))
        {
            problems.Add("The .NET folder was not given.");
        }
        else if (!Directory.Exists(dotnetRoot))
        {
            problems.Add($"The .NET folder '{dotnetRoot}' does not exist.");
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            problems.Add("The target was not given. A target looks like net11.0.");
        }
        else if (ParseTarget(target) is null)
        {
            problems.Add($"'{target}' is not a target name. A target is 'net' followed by a version with a dot, for example net11.0.");
        }

        return problems;
    }

    public static (int Major, int Minor)? ParseTarget(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!target.StartsWith("net", StringComparison.Ordinal))
        {
            return null;
        }

        string version = target[3..];
        int dot = version.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == version.Length - 1)
        {
            return null;
        }

        string majorText = version[..dot];
        string minorText = version[(dot + 1)..];
        if (!AllDigits(majorText) || !AllDigits(minorText)
            || !int.TryParse(majorText, NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(minorText, NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
        {
            return null;
        }

        return major >= 5 ? (major, minor) : null;
    }

    private static bool AllDigits(string text) => text.Length is > 0 and <= 4 && text.All(char.IsAsciiDigit);

    private readonly record struct PackVersion(Version Number, bool IsPreview) : IComparable<PackVersion>
    {
        public static PackVersion? Parse(string text)
        {
            int dash = text.IndexOf('-', StringComparison.Ordinal);
            string number = dash < 0 ? text : text[..dash];
            return Version.TryParse(number, out Version? parsed) ? new PackVersion(parsed, dash >= 0) : null;
        }

        public int CompareTo(PackVersion other)
        {
            int byNumber = Number.CompareTo(other.Number);
            return byNumber != 0 ? byNumber : other.IsPreview.CompareTo(IsPreview);
        }
    }
}
