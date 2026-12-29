using System.Text.Json;

namespace AgniWeb.Tool;

internal static class PackageWarnings
{
    private const string Unknown = "Agni reported a package warning that could not be read. Check the package report before deployment.";

    internal static IReadOnlyList<string> Read(JsonElement result, IReadOnlyList<PackagePart> packages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!result.TryGetProperty("securityWarnings", out JsonElement warnings))
        {
            return [];
        }

        if (warnings.ValueKind != JsonValueKind.Array || warnings.GetRawText().Length > Frame.Most)
        {
            return [Unknown];
        }

        var inventory = packages.ToDictionary(static item => item.Name, StringComparer.OrdinalIgnoreCase);
        SortedSet<string> messages = new(StringComparer.Ordinal);
        foreach (JsonElement row in warnings.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            messages.Add(row.ValueKind == JsonValueKind.String ? Describe(row.GetString()!, inventory) : Unknown);
        }

        return [.. messages];
    }

    private static string Describe(string text, Dictionary<string, PackagePart> inventory)
    {
        const string marker = "has a known security problem (";
        string[] words = text.Split(' ', 5);
        if (words is not ["the", "package", var name, var version, var detail]
            || !inventory.TryGetValue(name, out PackagePart? package) || package.Version != version
            || !detail.StartsWith(marker, StringComparison.Ordinal))
        {
            return Unknown;
        }

        int end = detail.IndexOf(')', marker.Length);
        if (end < 0 || detail[marker.Length..end] is not ("low" or "moderate" or "high" or "critical"))
        {
            return Unknown;
        }

        string message = $"Agni reports a {detail[marker.Length..end]} severity security warning for {package.Name} {package.Version}.";
        int suffix = detail.IndexOf(". If a repaired version exists", end, StringComparison.Ordinal);
        if (suffix > end + 3 && detail.AsSpan(end + 1).StartsWith(": ", StringComparison.Ordinal)
            && Uri.TryCreate(detail[(end + 3)..suffix], UriKind.Absolute, out Uri? link)
            && link.Scheme == Uri.UriSchemeHttps && link.UserInfo.Length == 0 && link.IsWellFormedOriginalString())
        {
            message += " " + link.GetLeftPart(UriPartial.Path);
        }

        return message;
    }

    internal static async Task WriteAsync(IReadOnlyList<string> messages, TextWriter writer, CancellationToken cancellationToken)
    {
        foreach (string message in messages)
        {
            await writer.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
