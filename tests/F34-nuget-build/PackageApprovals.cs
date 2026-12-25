using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace Agni.Tests.NugetBuild;

internal static class PackageApprovals
{
    private static readonly string[] Feeds = ["source", "feed"];

    public static async Task WriteAsync(string projectFolder, CancellationToken cancellationToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var approvals = new List<object>();
        foreach (string archive in Feeds.Select(name => Path.Combine(projectFolder, name)).Where(Directory.Exists)
            .SelectMany(static folder => Directory.EnumerateFiles(folder, "*.nupkg")).Order(StringComparer.Ordinal))
        {
            byte[] bytes = await File.ReadAllBytesAsync(archive, cancellationToken).ConfigureAwait(false);
            (string name, string version) = await IdentityAsync(bytes, cancellationToken).ConfigureAwait(false);
            approvals.Add(new
            {
                name,
                version,
                hash = "sha512-" + Convert.ToBase64String(SHA512.HashData(bytes)),
                approvedBy = "Agni tests",
                approvedAt = now,
                publishedAt = now.AddYears(-1),
            });
        }

        await File.WriteAllTextAsync(Path.Combine(projectFolder, "agni.packages.json"), JsonSerializer.Serialize(approvals), cancellationToken)
            .ConfigureAwait(false);
        await SaveVulnerabilityAnswerAsync(projectFolder, cancellationToken).ConfigureAwait(false);
    }

    public static async Task SaveVulnerabilityAnswerAsync(string projectFolder, CancellationToken cancellationToken)
    {
        string state = Directory.CreateDirectory(Path.Combine(projectFolder, ".agni")).FullName;
        var answer = new
        {
            checkedAt = DateTimeOffset.UtcNow,
            advisories = new[] { new { name = "Agni.Unrelated", url = "https://example.invalid/unrelated", severity = 3, versions = "[1.0.0]" } },
            availableVersions = new Dictionary<string, string[]>(),
        };
        await File.WriteAllTextAsync(Path.Combine(state, "nuget-advisories.json"), JsonSerializer.Serialize(answer), cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string Name, string Version)> IdentityAsync(byte[] archive, CancellationToken cancellationToken)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        await using Stream manifest = zip.Entries.Single(static entry => entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase)).Open();
        XDocument document = await XDocument.LoadAsync(manifest, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        string Value(string name) => document.Descendants().First(element => element.Name.LocalName == name).Value;
        return (Value("id"), Value("version"));
    }
}
