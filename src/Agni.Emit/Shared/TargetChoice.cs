using System.Globalization;

namespace Agni.Emit;

public static class TargetChoice
{
    public static Outcome<TargetProfile> Choose(string? text) => Choose(text, TargetProfiles.All);

    public static Outcome<TargetProfile> Choose(string? text, IReadOnlyList<TargetProfile> supported)
    {
        ArgumentNullException.ThrowIfNull(supported);
        string target = text?.Trim() ?? string.Empty;
        if (target.Length == 0)
        {
            return Outcome.Failed<TargetProfile>("The target is empty. Write it like " + supported[0].Moniker + ".");
        }

        if (!TryParseMajor(target, out int major))
        {
            return Outcome.Failed<TargetProfile>("'" + target + "' is not a .NET target. Write it like " + supported[0].Moniker + ".");
        }

        foreach (TargetProfile profile in supported)
        {
            if (profile.Major == major)
            {
                return Outcome.Ok<TargetProfile>(profile);
            }
        }

        int oldest = supported.Min(p => p.Major);
        int newest = supported.Max(p => p.Major);
        string list = string.Join(", ", supported.Select(p => p.Moniker));
        string number = major.ToString(CultureInfo.InvariantCulture);
        if (major < oldest)
        {
            return Outcome.Failed<TargetProfile>(
                "Agni supports " + list + ". '" + target + "' is older than the minimum .NET "
                + oldest.ToString(CultureInfo.InvariantCulture) + ".");
        }

        if (major > newest)
        {
            return Outcome.Failed<TargetProfile>(
                target + " is not supported yet; it is added when .NET " + number + " is released.");
        }

        return Outcome.Failed<TargetProfile>("'" + target + "' is not a supported target. Agni supports " + list + ".");
    }

    public static IReadOnlyList<string> CheckCapability(string capability, TargetProfile target) =>
        CheckCapability(capability, target, TargetProfiles.All);

    public static IReadOnlyList<string> CheckCapability(string capability, TargetProfile target, IReadOnlyList<TargetProfile> supported)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(capability);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(supported);
        if (target.Provides(capability))
        {
            return [];
        }

        TargetProfile? needed = supported.Where(p => p.Provides(capability)).OrderBy(p => p.Major).FirstOrDefault();
        if (needed is null)
        {
            return ["No supported .NET version provides '" + capability + "'."];
        }

        return ["'" + capability + "' needs " + needed.Moniker + " or newer, but the target is " + target.Moniker
            + ". Set the target to " + needed.Moniker + " or newer."];
    }

    private static bool TryParseMajor(string target, out int major)
    {
        major = 0;
        const string Prefix = "net";
        const string Suffix = ".0";
        if (target.Length <= Prefix.Length + Suffix.Length
            || !target.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            || !target.EndsWith(Suffix, StringComparison.Ordinal))
        {
            return false;
        }

        string digits = target[Prefix.Length..^Suffix.Length];
        return digits.All(char.IsAsciiDigit)
            && digits[0] != '0'
            && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out major);
    }
}
