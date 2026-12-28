using System.Globalization;
using AgniWatch.Dotnet;

namespace AgniWeb.Tool;

internal static class DotnetWarning
{
    public static Task WriteAsync(string runtime, string inside, TextWriter output, CancellationToken cancellationToken) =>
        WriteAsync(runtime, inside, output, new DotnetCheck(), cancellationToken);

    internal static async Task WriteAsync(string runtime, string inside, TextWriter output, DotnetCheck check, CancellationToken cancellationToken)
    {
        HashSet<string> versions = new(StringComparer.Ordinal) { runtime };
        if (Version.TryParse(inside, out _))
        {
            versions.Add(inside);
        }

        foreach (string version in versions)
        {
            DotnetCheckResult result = await check.CheckAsync(version, cancellationToken).ConfigureAwait(false);
            if (result.Status == DotnetStatus.UpdateNeeded)
            {
                await output.WriteLineAsync(Format(result).AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal static string Format(DotnetCheckResult result)
    {
        string newer = result.NewerVersion ?? "a newer version";
        string date = result.NewerDate is { } d ? string.Create(CultureInfo.InvariantCulture, $" ({d:yyyy-MM-dd})") : "";
        string cves = result.Cves.Count > 0 ? $" ({string.Join(", ", result.Cves)})" : "";
        string major = result.Version.Split('.')[0];
        string trouble = result.Unsupported && result.Cves.Count == 0 ? "gets no security updates any more" : $"has known security problems{cves}";
        if (result.Unsupported && result.NewerVersion == result.Version)
        {
            return $"WARNING: .NET {result.Version} {trouble}. Move this website to a newer main version of .NET: https://dotnet.microsoft.com/download";
        }

        return $"WARNING: .NET {result.Version} {trouble}. Install .NET {newer}{date} (SDK {major}) from https://dotnet.microsoft.com/download, run agniweb build again and copy the files again.";
    }
}
