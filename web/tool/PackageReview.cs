using System.Globalization;
using System.Text.Json;
using AgniWatch;

namespace AgniWeb.Tool;

internal sealed record PackageReview(string Name, string Version, string Content, string Source, string Publisher,
    string PublishedAt, string Reviewer, string ApprovedAt, bool Approved)
{
    private const string Invalid = "Provide a private, complete package review file outside the project using its full path.";
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerOptions.Strict)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 3,
    };

    internal static async Task<IReadOnlyList<PackageReview>> ReadAsync(string path, string project,
        IReadOnlyList<PackagePart> packages, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                throw new NotBuiltException(Invalid);
            }

            string full = Path.GetFullPath(path);
            string relative = Path.GetRelativePath(project, full);
            if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new NotBuiltException(Invalid);
            }

            string folder = Path.GetDirectoryName(full) ?? throw new NotBuiltException(Invalid);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            {
                throw new NotBuiltException(Invalid);
            }

            LogFile.CheckReadable(folder);
            byte[] bytes = await PackageInventory.ReadRecordAsync(full, Invalid, privateFile: true, cancellationToken).ConfigureAwait(false);
            var entries = JsonSerializer.Deserialize<PackageReview[]>(bytes, Strict);
            if (entries is null || entries.Length != packages.Count || entries.Length == 0 || entries.Contains(null))
            {
                throw new NotBuiltException("The package review must cover every locked package exactly once.");
            }

            Array.Sort(entries, static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            for (int i = 0; i < packages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries[i].Check(packages[i], now);
            }

            return Array.AsReadOnly(entries);
        }
        catch (Exception error) when (error is IOException or SecretProblem or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new NotBuiltException(Invalid, error);
        }
    }

    private void Check(PackagePart part, DateTimeOffset now)
    {
        if (!Approved || Name != part.Name || Version != part.Version || Content != part.Content
            || !Label(Source) || !Label(Publisher) || !Label(Reviewer)
            || !Instant(PublishedAt, out var published) || !Instant(ApprovedAt, out var confirmed)
            || published > confirmed || confirmed > now)
        {
            throw new NotBuiltException($"The operator must approve the exact package {part.Name} {part.Version} with verified source, publisher and dates.");
        }

        if (now - published < TimeSpan.FromDays(7))
        {
            throw new NotBuiltException($"The package {part.Name} {part.Version} is less than seven days old.");
        }
    }

    private static bool Label(string value) => value is { Length: > 0 and <= 256 } && value.Trim() == value
        && !value.Any(static c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    private static bool Instant(string value, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(value, ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out instant)
        && instant != default;
}
