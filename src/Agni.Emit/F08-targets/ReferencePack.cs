using System.Globalization;

namespace Agni.Emit;

public static class ReferencePack
{
    private const string PackName = "Microsoft.NETCore.App.Ref";

    public static async Task<Outcome<string>> LocateAsync(TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(dotnetRoot))
        {
            return Outcome.Failed<string>("No .NET folder was given, so the " + profile.Moniker + " reference libraries cannot be found.");
        }

        string? folder = await Task.Run(() => Find(profile, dotnetRoot, PackName, cancellationToken), cancellationToken).ConfigureAwait(false);
        return folder is not null
            ? Outcome.Ok<string>(folder)
            : Outcome.Failed<string>(
                "The .NET " + profile.Major.ToString(CultureInfo.InvariantCulture) + " reference libraries were not found under '" + dotnetRoot
                + "'. Install the .NET " + profile.Major.ToString(CultureInfo.InvariantCulture) + " SDK; they belong in packs/" + PackName + "/"
                + profile.Major.ToString(CultureInfo.InvariantCulture) + ".x/ref/" + profile.Moniker + ".");
    }

    internal static string? Find(TargetProfile profile, string dotnetRoot, string packName, CancellationToken cancellationToken)
    {
        string packs = Path.Combine(dotnetRoot, "packs", packName);
        if (!Directory.Exists(packs))
        {
            return null;
        }

        var candidates = new List<(Version Number, bool Stable, string Name)>();
        foreach (string directory in Directory.EnumerateDirectories(packs))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(directory);
            int dash = name.IndexOf('-', StringComparison.Ordinal);
            string core = dash < 0 ? name : name[..dash];
            if (Version.TryParse(core, out Version? number) && number.Major == profile.Major
                && Directory.Exists(Path.Combine(directory, profile.ReferenceSubfolder)))
            {
                candidates.Add((number, dash < 0, name));
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        (Version Number, bool Stable, string Name) best = candidates
            .OrderByDescending(c => c.Number)
            .ThenByDescending(c => c.Stable)
            .ThenByDescending(c => c.Name, StringComparer.Ordinal)
            .First();
        return Path.Combine(packs, best.Name, profile.ReferenceSubfolder);
    }
}
