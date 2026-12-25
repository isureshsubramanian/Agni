using Agni.Diagnostics;

namespace Agni.Cli;

public static partial class ProjectFileReader
{
    private const string WebSection = "web";

    private static void ReadWebSection(ReadState state, int first, int last)
    {
        state.InPackages = false;
        state.InDatabase = false;
        state.InWeb = true;
        if (state.WebHeader is not null)
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, first, last, "Keep one [web] section.");
            return;
        }

        state.WebHeader = TextSpan.FromBounds(first, last);
    }

    private static void ReadWebSetting(ReadState state, string key, int start, int keyEnd, int valueStart, int end)
    {
        if (key is not ("calls" or "redirects" or "other_sites"))
        {
            state.Add(DiagnosticCodes.ProjectWebUnknownKey, start, keyEnd, "The settings under [web] are calls, redirects and other_sites.");
            return;
        }

        if (state.WebValues.ContainsKey(key))
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, start, keyEnd, $"Keep one {key} setting under [web].");
            return;
        }

        string? value = ReadQuotedText(state, valueStart, end);
        if (value is null)
        {
            return;
        }

        string[] sites = string.IsNullOrWhiteSpace(value) ? [] : value.Split(',', StringSplitOptions.TrimEntries);
        if (sites.Any(static site => !IsHttpsSite(site)))
        {
            state.Add(DiagnosticCodes.ProjectWebInvalidSite, valueStart, end,
                $"Write {key} as a comma-separated list of HTTPS sites, such as https://example.com, without credentials, paths, queries or fragments.");
            return;
        }

        state.WebValues.Add(key, Array.AsReadOnly(sites));
    }

    private static bool IsHttpsSite(string site) =>
        site.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        && site.AsSpan("https://".Length).IndexOfAny("/?#@%") < 0
        && !site.EndsWith(':')
        && !site.Any(static character => char.IsWhiteSpace(character) || char.IsControl(character))
        && Uri.TryCreate(site, UriKind.Absolute, out Uri? address)
        && address.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
        && address.Port > 0;
}
