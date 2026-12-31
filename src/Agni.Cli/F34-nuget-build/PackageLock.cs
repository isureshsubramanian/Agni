using System.Globalization;
using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed record LockedPackage(string Name, string Version, string Hash, int Line);

internal sealed record PackageLockReading(IReadOnlyList<LockedPackage> Packages, IReadOnlyList<string> Problems);

internal static class PackageLock
{
    public const string FileName = "agni.lock";

    public const string HashPrefix = "sha512-";

    private const string Header = "# agni.lock is written by Agni: each package with its exact version and content hash. Do not edit it.";

    public static PackageLockReading Read(string shownPath, string text)
    {
        ArgumentNullException.ThrowIfNull(shownPath);
        ArgumentNullException.ThrowIfNull(text);
        var packages = new List<LockedPackage>();
        var problems = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            int number = index + 1;
            string line = lines[index].Trim(' ', '\t');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !PackageUses.IsPackageName(parts[0]) || !ProjectFileReader.IsExactPackageVersion(parts[1]) || !IsHash(parts[2]))
            {
                problems.Add(Problem(DiagnosticCodes.PackageLockNotUnderstood, shownPath, number,
                    "This line of agni.lock is not a package, an exact version and a sha512- content hash separated by spaces. "
                    + "Undo the hand edit, or delete agni.lock and run agni add."));
                continue;
            }

            string key = Key(parts[0], parts[1]);
            if (seen.TryGetValue(key, out int earlier))
            {
                problems.Add(Problem(DiagnosticCodes.PackageLockNotUnderstood, shownPath, number,
                    string.Create(CultureInfo.InvariantCulture, $"The package '{parts[0]}' {parts[1]} is already locked on line {earlier}. Keep one of the two lines.")));
                continue;
            }

            seen[key] = number;
            packages.Add(new LockedPackage(parts[0], parts[1], parts[2][HashPrefix.Length..], number));
        }

        return new PackageLockReading(packages, problems);
    }

    internal static IReadOnlyList<string> CheckHashes(string shownLock, IReadOnlyList<LockedPackage> locked, IReadOnlyList<RestoredPackage> restored)
    {
        var lockedByKey = locked.ToDictionary(static p => PackageLock.Key(p.Name, p.Version), StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (RestoredPackage package in restored)
        {
            if (lockedByKey.TryGetValue(PackageLock.Key(package.Name, package.Version), out LockedPackage? entry)
                && !string.Equals(entry.Hash, package.Hash, StringComparison.Ordinal))
            {
                changed.Add(Problem(DiagnosticCodes.PackageHashChanged, shownLock, entry.Line,
                    $"The package '{package.Name}' {package.Version} has a different content hash than agni.lock records, so it is not the package used before."));
            }
        }

        return changed;
    }

    internal static IReadOnlyList<string> Changes(IReadOnlyList<LockedPackage> locked, IReadOnlyList<RestoredPackage> restored, bool includeUnused)
    {
        var changes = new List<string>();
        foreach (RestoredPackage package in restored.OrderBy(static p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            LockedPackage[] before = [.. locked.Where(p => string.Equals(p.Name, package.Name, StringComparison.OrdinalIgnoreCase))];
            if (!before.Any(p => string.Equals(p.Version, package.Version, StringComparison.OrdinalIgnoreCase)))
            {
                changes.Add(before.Length == 0
                    ? $"{package.Name} {package.Version} is new"
                    : $"{package.Name} was {string.Join(" and ", before.Select(static p => p.Version))} and is now {package.Version}");
            }
        }

        if (includeUnused)
        {
            changes.AddRange(locked.Where(p => !restored.Any(r => string.Equals(r.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(static p => $"{p.Name} {p.Version} is no longer used"));
        }

        return changes;
    }

    public static string Write(IEnumerable<(string Name, string Version, string Hash)> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var text = new StringBuilder();
        text.Append(Header).Append('\n');
        foreach ((string name, string version, string hash) in packages
            .OrderBy(static p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static p => p.Name, StringComparer.Ordinal)
            .ThenBy(static p => p.Version, StringComparer.Ordinal))
        {
            text.Append(name).Append(' ').Append(version).Append(' ').Append(HashPrefix).Append(hash).Append('\n');
        }

        return text.ToString();
    }

    public static string Key(string name, string version) =>
        name.ToLowerInvariant() + "/" + version.ToLowerInvariant();

    internal static string Problem(DiagnosticCodeInfo code, string shownPath, int line, string message) =>
        string.Create(CultureInfo.InvariantCulture, $"{code.Code}: {shownPath}:{line}:1: {message}");

    private static bool IsHash(string text)
    {
        if (!text.StartsWith(HashPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[66];
        return Convert.TryFromBase64String(text[HashPrefix.Length..], bytes, out int written) && written == 64;
    }
}
