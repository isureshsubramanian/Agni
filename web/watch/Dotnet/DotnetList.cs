using System.Globalization;
using System.Text.Json;

namespace AgniWatch.Dotnet;

internal static class DotnetList
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(180);

    public static bool TryParseVersion(string? text, out Version? version, out string normalized)
    {
        version = null;
        normalized = "";
        if (string.IsNullOrEmpty(text) || text.Length > 32)
        {
            return false;
        }

        foreach (char letter in text)
        {
            if (letter != '.' && !char.IsAsciiDigit(letter))
            {
                return false;
            }
        }

        if (text[0] == '.' || text[^1] == '.' || text.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        if (!Version.TryParse(text, out Version? parsed) || parsed.Major <= 0 || parsed.Minor < 0 || parsed.Build < 0)
        {
            return false;
        }

        int revision = parsed.Revision < 0 ? 0 : parsed.Revision;
        version = new Version(parsed.Major, parsed.Minor, parsed.Build, revision);
        normalized = revision > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{parsed.Major}.{parsed.Minor}.{parsed.Build}.{revision}")
            : string.Create(CultureInfo.InvariantCulture, $"{parsed.Major}.{parsed.Minor}.{parsed.Build}");
        return true;
    }

    public static DotnetCheckResult Judge(string json, string versionText, DateTimeOffset now)
    {
        if (!TryParseVersion(versionText, out Version? target, out string normalizedTarget) || target is null)
        {
            return Unknown(versionText, now, "The .NET version is not valid.");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return JudgeDocument(document.RootElement, target, normalizedTarget, now);
        }
        catch (JsonException)
        {
            return Unknown(normalizedTarget, now, "Microsoft's list is damaged and could not be read.");
        }
    }

    private static DotnetCheckResult JudgeDocument(JsonElement root, Version target, string normalizedTarget, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Unknown(normalizedTarget, now, "Microsoft's list is damaged.");
        }

        string channel = string.Create(CultureInfo.InvariantCulture, $"{target.Major}.{target.Minor}");
        if (TextOf(root, "channel-version") != channel)
        {
            return Unknown(normalizedTarget, now, $"The downloaded list is for another .NET version, not .NET {channel}.");
        }

        if (!root.TryGetProperty("releases", out JsonElement releasesElement) || releasesElement.ValueKind != JsonValueKind.Array || releasesElement.GetArrayLength() == 0)
        {
            return Unknown(normalizedTarget, now, "Microsoft's list has no releases.");
        }

        List<Release> releases = [];
        DateOnly? newestDate = null;
        foreach (JsonElement item in releasesElement.EnumerateArray())
        {
            if (ReadRelease(item, target, channel, out Release? release, out bool skip, out string problem))
            {
                if (!skip && release is not null)
                {
                    releases.Add(release);
                    if (newestDate is null || release.Date > newestDate)
                    {
                        newestDate = release.Date;
                    }
                }
            }
            else
            {
                return Unknown(normalizedTarget, now, problem);
            }
        }

        if (releases.Count == 0 || newestDate is null)
        {
            return Unknown(normalizedTarget, now, $"Microsoft's list has no releases for .NET {channel}.");
        }

        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);
        if (newestDate.Value > today.AddDays(2))
        {
            return Unknown(normalizedTarget, now, "Microsoft's list has a date in the future.");
        }

        DateOnly? end = TextOf(root, "eol-date") is { } written && TryParseDate(written, out DateOnly parsedEnd) ? parsedEnd : null;
        bool unsupported = TextOf(root, "support-phase") == "eol" || end < today;
        if (!unsupported && today.DayNumber - newestDate.Value.DayNumber > (int)MaxAge.TotalDays)
        {
            return Unknown(normalizedTarget, now, "Microsoft's list is too old to trust.");
        }

        Release latest = releases.MaxBy(static one => one.Version)!;
        if (TextOf(root, "latest-release") != latest.VersionText)
        {
            return Unknown(normalizedTarget, now, "Microsoft's list is incomplete: its newest release is missing.");
        }

        if (latest.Version < target)
        {
            return Unknown(normalizedTarget, now, $"Microsoft's list is older than .NET {normalizedTarget}.");
        }

        List<string> cves = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        bool securityUpdate = false;
        foreach (Release release in releases.OrderByDescending(static one => one.Version))
        {
            if (release.Version <= target || !release.Security && release.Cves.Count == 0)
            {
                continue;
            }

            securityUpdate = true;
            foreach (string cve in release.Cves)
            {
                if (seen.Add(cve))
                {
                    cves.Add(cve);
                }
            }
        }

        if (!securityUpdate && !unsupported)
        {
            HashSet<Version> listed = [.. releases.Select(static one => one.Version)];
            for (int build = target.Build; build <= latest.Version.Build; build++)
            {
                if (!listed.Contains(new Version(target.Major, target.Minor, build, 0)))
                {
                    return Unknown(normalizedTarget, now, $"Microsoft's list is incomplete: .NET {channel}.{build} is missing.");
                }
            }
        }

        return new DotnetCheckResult(
            securityUpdate || unsupported ? DotnetStatus.UpdateNeeded : DotnetStatus.Safe,
            normalizedTarget,
            now,
            latest.VersionText,
            latest.Date,
            cves,
            FromCache: false,
            CheckDue: false,
            Problem: "")
        { Unsupported = unsupported };
    }

    private static string? TextOf(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadRelease(JsonElement item, Version target, string channel, out Release? release, out bool skip, out string problem)
    {
        release = null;
        skip = false;
        problem = "";
        if (item.ValueKind != JsonValueKind.Object)
        {
            problem = "Microsoft's list is damaged.";
            return false;
        }

        if (!item.TryGetProperty("release-version", out JsonElement versionElement) || versionElement.ValueKind != JsonValueKind.String
            || versionElement.GetString() is not { Length: > 0 } rawVersion)
        {
            problem = "Microsoft's list is missing a release version.";
            return false;
        }

        if (!item.TryGetProperty("release-date", out JsonElement dateElement) || dateElement.ValueKind != JsonValueKind.String
            || !TryParseDate(dateElement.GetString(), out DateOnly date))
        {
            problem = "Microsoft's list has a missing or invalid release date.";
            return false;
        }

        if (!item.TryGetProperty("security", out JsonElement securityElement) || securityElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            problem = "Microsoft's list is missing security information.";
            return false;
        }

        bool security = securityElement.GetBoolean();
        if (rawVersion.Contains('-', StringComparison.Ordinal))
        {
            if (!IsSafePrerelease(rawVersion, channel))
            {
                problem = rawVersion.StartsWith(channel + ".", StringComparison.Ordinal)
                    ? "Microsoft's list has an invalid release version."
                    : $"The downloaded list is for another .NET version, not .NET {channel}.";
                return false;
            }

            skip = true;
            return true;
        }

        if (!TryParseVersion(rawVersion, out Version? parsed, out string normalized) || parsed is null)
        {
            problem = "Microsoft's list has an invalid release version.";
            return false;
        }

        if (parsed.Major != target.Major || parsed.Minor != target.Minor)
        {
            problem = $"The downloaded list is for another .NET version, not .NET {channel}.";
            return false;
        }

        List<string> cves = [];
        if (item.TryGetProperty("cve-list", out JsonElement cveElement))
        {
            if (cveElement.ValueKind != JsonValueKind.Array)
            {
                problem = "Microsoft's list has damaged CVE entries.";
                return false;
            }

            foreach (JsonElement entry in cveElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object
                    || !entry.TryGetProperty("cve-id", out JsonElement idElement)
                    || idElement.ValueKind != JsonValueKind.String
                    || !IsSafeCve(idElement.GetString(), out string cveId))
                {
                    problem = "Microsoft's list has a damaged CVE number.";
                    return false;
                }

                cves.Add(cveId);
            }
        }
        else if (security)
        {
            problem = "Microsoft's list is missing CVE numbers for a security update.";
            return false;
        }

        release = new Release(parsed, normalized, date, security, cves);
        return true;
    }

    private static bool IsSafePrerelease(string text, string channel)
    {
        if (text.Length > 64 || !text.StartsWith(channel + ".", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char letter in text)
        {
            if (letter is not ('.' or '-') && !char.IsAsciiLetterOrDigit(letter))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsSafeCve(string? text, out string cveId)
    {
        cveId = "";
        if (string.IsNullOrEmpty(text) || text.Length > 40 || !text.StartsWith("CVE-", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char letter in text)
        {
            if (letter != '-' && !char.IsAsciiLetterOrDigit(letter))
            {
                return false;
            }
        }

        cveId = text;
        return true;
    }

    private static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static DotnetCheckResult Unknown(string version, DateTimeOffset now, string problem) =>
        new(DotnetStatus.Unknown, version, now, null, null, [], FromCache: false, CheckDue: true, problem);

    private sealed record Release(Version Version, string VersionText, DateOnly Date, bool Security, IReadOnlyList<string> Cves);
}
