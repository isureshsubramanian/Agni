using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Dotnet;

internal static partial class DotnetTests
{
    private static readonly JsonSerializerOptions ReviewNames = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static PackageReview Approved(PackagePart part) => new(part.Name, part.Version, part.Content, "local-feed", "sample",
        "2026-12-21T12:00:00Z", "operator", "2026-12-22T12:00:00Z", true);

    private static async Task ReviewRowsAsync(CancellationToken cancellationToken)
    {
        using var records = AgniWeb.PrivateFolder.Create("agni-packages-");
        using Place application = new();
        string path = Path.Combine(records.Place, "review.json");
        PackagePart first = new("Agni.Web", "0.3.0", "sha512-" + Convert.ToBase64String(new byte[64]));
        PackagePart second = first with { Name = "Agni.Web.Wire" };
        PackagePart[] packages = [first, second];
        var a = Approved(first);
        var b = Approved(second);
        string valid = Records(b, a);
        (string Label, string Data, bool Expected)[] rows =
        [
            ("exactly seven days", valid, true),
            ("explicit offset", Records(a, b with { PublishedAt = "2026-12-21T17:30:00+05:30" }), true),
            ("too young", Records(a with { PublishedAt = "2026-12-21T12:00:00.001Z" }, b), false),
            ("missing zone", Records(a, b with { PublishedAt = "2026-12-21T12:00:00" }), false),
            ("approval before publication", Records(a with { ApprovedAt = "2026-12-20T12:00:00Z" }, b), false),
            ("approval in future", Records(a with { ApprovedAt = "2026-12-29T12:00:00Z" }, b), false),
            ("missing publisher", Records(a, b with { Publisher = " " }), false),
            ("missing source", Records(a, b with { Source = "" }), false),
            ("missing operator", Records(a, b with { Reviewer = "" }), false),
            ("declined", Records(a, b with { Approved = false }), false),
            ("new version", Records(a, b with { Version = "0.3.1" }), false),
            ("changed content", Records(a, b with { Content = "different" }), false),
            ("duplicate package", Records(a, a), false),
            ("missing indirect package", Records(a), false),
            ("extra record", Records(a, b, a), false),
            ("null item", "[null,null]", false),
            ("unknown field", valid.Replace("\"approved\":", "\"other\":0,\"approved\":", StringComparison.Ordinal), false),
            ("duplicate approval", valid.Replace("\"approved\":", "\"approved\":false,\"approved\":", StringComparison.Ordinal), false),
            ("bad JSON", "[", false),
        ];
        foreach ((string label, string data, bool expected) in rows)
        {
            await WriteReviewAsync(path, data, cancellationToken);
            Check.Equal(expected, await AcceptedAsync(application.Folder, cancellationToken), label);
        }

        await WriteReviewAsync(path, valid, cancellationToken);
        Check.True(!await AcceptedAsync(records.Place, cancellationToken), "in project");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Check.True(!await AcceptedAsync(application.Folder, cancellationToken), "shared record");
        }

        async Task<bool> AcceptedAsync(string project, CancellationToken stop)
        {
            try
            {
                var result = await PackageReview.ReadAsync(path, project, packages, Now, stop);
                return result.Count == 2 && result[0].Name == first.Name && result[1].Name == second.Name;
            }
            catch (NotBuiltException)
            {
                return false;
            }
        }
    }

    private static string Records(params PackageReview[] entries) => JsonSerializer.Serialize(entries, ReviewNames);

    private static async Task WriteReviewAsync(string path, string data, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, data, cancellationToken);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
