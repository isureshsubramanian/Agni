using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Web.Tests.PackageTrust;

internal static class PackageSafetyTests
{
    [Test]
    private static async Task Approval_reviews_indirect_packages_and_can_migrate_an_existing_graph(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage parent = await fixture.MakeAsync("Parent", ["Child"], [], cancellationToken).ConfigureAwait(false);
        RestoredPackage child = await fixture.MakeAsync("Child", [], ["buildTransitive/net11.0/Child.targets", "build/net8.0/_._", "tools/in\u001bit.ps1"], cancellationToken)
            .ConfigureAwait(false);
        using var display = new StringWriter(CultureInfo.InvariantCulture);
        using var terminal = new StringReader("yes\nPat Reviewer\n");
        PackageSafetyResult result = await fixture.Safety.ApproveAsync(fixture.Folder, [parent, child], [new ProjectPackage("Parent", "1.0.0")],
            [], terminal, display, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, result.Problems.Length, string.Join(Environment.NewLine, result.Problems));
        Check.Equal(2, result.Approvals.Length);
        Check.Contains("Child 1.0.0 (indirect), age 7.00 days, owner Child owner", display.ToString());
        Check.Contains("Parent 1.0.0 (direct), age 7.00 days, owner Parent owner, dependencies Child", display.ToString());
        Check.Contains("Child brings files for other build tools: buildTransitive/net11.0/Child.targets, tools/in it.ps1. Agni ignores them", display.ToString());
        Check.DoesNotContain("Parent brings files", display.ToString());
        Check.Contains($"dependencies none, sha512-{child.Hash}, source https://api.nuget.org/v3/index.json", display.ToString());
        string path = Path.Combine(fixture.Folder, PackageSafety.ApprovalFile);
        await PackageJson.WriteAsync(path, result.Approvals, cancellationToken).ConfigureAwait(false);
        PackageApproval[] read = await PackageSafety.ReadApprovalsAsync(path, fixture.Clock.Now, cancellationToken).ConfigureAwait(false);
        Check.Equal("Pat Reviewer", read[0].ApprovedBy);
        Check.Equal(fixture.Clock.Now, read[0].ApprovedAt);
        Check.Equal("sha512-" + child.Hash, read[0].Hash);
        PackageSafetyResult build = await fixture.Safety.CheckAsync(fixture.Folder, [parent, child], read, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, build.Problems.Length, string.Join(Environment.NewLine, build.Problems));
    }

    [Test]
    private static async Task Build_requires_the_exact_approved_indirect_version_and_hash(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage parent = await fixture.MakeAsync("Parent", ["Child"], [], cancellationToken).ConfigureAwait(false);
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        (PackageApproval[] Approvals, string Message)[] rows =
        [
            ([fixture.Approval(parent)], "not approved in agni.packages.json: Child 1.0.0."),
            ([fixture.Approval(parent), fixture.Approval(child) with { Version = "1.0.1" }], "not approved in agni.packages.json: Child 1.0.0."),
            ([fixture.Approval(parent), fixture.Approval(child) with { Hash = "sha512-" + parent.Hash }], "different content hash"),
        ];

        foreach (var row in rows)
        {
            PackageSafetyResult result = await fixture.Safety.CheckAsync(fixture.Folder, [parent, child], row.Approvals, cancellationToken)
                .ConfigureAwait(false);
            Check.Contains(row.Message, string.Join(Environment.NewLine, result.Problems));
        }

        RestoredPackage lookAlike = await fixture.MakeAsync("\u0421hild", [], [], cancellationToken).ConfigureAwait(false);
        using var terminal = new StringReader("yes\nPat\nfix\nyes\n");
        PackageSafetyResult imitated = await fixture.Safety.ApproveAsync(fixture.Folder, [lookAlike], [], [], terminal, TextWriter.Null, cancellationToken)
            .ConfigureAwait(false);
        Check.Contains("The package '\\u0421hild' was refused.", string.Join(Environment.NewLine, imitated.Problems));

        await StartingListAsync(fixture, parent, child, cancellationToken).ConfigureAwait(false);
        StartingPackages delivered = StartingPackages.Default;
        Check.SameItems(["Microsoft.Data.Sqlite", "Npgsql", "Microsoft.Data.SqlClient"], delivered.Drivers.Select(static driver => driver.Name));
        foreach (StartingDriver driver in delivered.Drivers)
        {
            Check.True(delivered.Find(driver.Name.ToUpperInvariant(), driver.Version) is not null, driver.Name);
            string guide = await File.ReadAllTextAsync(Path.Combine(PackageSafetyCommands.Root, "skills", "agni", "DATABASE.md"), cancellationToken).ConfigureAwait(false);
            Check.Contains($"agni add {driver.Name} --version {driver.Version}`", guide);
        }
    }

    private static async Task StartingListAsync(PackageSafetyFixture fixture, RestoredPackage parent, RestoredPackage child, CancellationToken cancellationToken)
    {
        DateTimeOffset old = fixture.Clock.Now.AddDays(-7);
        var first = new StartingPackage("PARENT", "1.0.0", "sha512-" + parent.Hash, old);
        var second = new StartingPackage("Child", "1.0.0", "sha512-" + child.Hash, old);
        string hole = """{"child":[{"url":"https://example.invalid/hole","severity":2,"versions":"[1.0.0]"}]}""";
        string harmless = fixture.Feed.Advisories;
        (StartingPackage[] Listed, PackageApproval[] Approvals, string Advisories, string Message)[] rows =
        [
            ([first, second], [], harmless, ""),
            ([first], [], harmless, "not approved in agni.packages.json: Child 1.0.0."),
            ([first, second with { Hash = first.Hash }], [fixture.Approval(child)], harmless, "different content hash than Agni's starting list"),
            ([first, second with { PublishedAt = old.AddDays(1) }], [], harmless, "under 7 days old"),
            ([first, second], [], hole, "has a high vulnerability"),
        ];
        foreach (var row in rows)
        {
            fixture.Feed.Advisories = row.Advisories;
            fixture.Clock.Now = fixture.Clock.Now.AddHours(1);
            PackageSafety safety = fixture.SafetyWith(row.Listed);
            PackageSafetyResult built = await safety.CheckAsync(fixture.Folder, [parent, child], row.Approvals, cancellationToken).ConfigureAwait(false);
            PackageSafetyResult added = await safety.ApproveAsync(fixture.Folder, [parent, child], [new ProjectPackage("Parent", "1.0.0")],
                row.Approvals, null, TextWriter.Null, cancellationToken).ConfigureAwait(false);
            Check.Contains(row.Message, string.Join(Environment.NewLine, built.Problems));
            Check.Equal(row.Message.Length == 0, built.Problems.Length == 0, string.Join(Environment.NewLine, built.Problems));
            Check.Equal(row.Message.Length == 0, added.Problems.Length == 0, "add without a terminal: " + string.Join(Environment.NewLine, added.Problems));
            Check.Equal(0, added.Approvals.Length);
        }

        fixture.Feed.Advisories = harmless;
    }

    [Test]
    private static async Task Early_release_requires_an_additional_explicit_urgent_approval(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        fixture.Feed.Published = "2026-06-24T12:00:01Z";
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        foreach (string reply in new[] { "no\n", "yes\nPat\nA production fix\nno\n", "yes\nPat\n\n" })
        {
            using var terminal = new StringReader(reply);
            PackageSafetyResult denied = await fixture.Safety.ApproveAsync(fixture.Folder, [child], [], [], terminal, TextWriter.Null, cancellationToken)
                .ConfigureAwait(false);
            Check.Equal(0, denied.Approvals.Length);
            Check.Equal(1, denied.Problems.Length);
        }

        using var approvedTerminal = new StringReader("yes\nPat\nA production fix\nyes\n");
        PackageSafetyResult result = await fixture.Safety.ApproveAsync(fixture.Folder, [child], [], [], approvedTerminal, TextWriter.Null, cancellationToken)
            .ConfigureAwait(false);
        PackageApproval approval = result.Approvals.Single();
        Check.Equal("A production fix", approval.Urgent!.Reason);
        Check.Equal("Pat", approval.Urgent.ApprovedBy);
        PackageSafetyResult refused = await fixture.Safety.CheckAsync(fixture.Folder, [child], [approval with { Urgent = null }], cancellationToken)
            .ConfigureAwait(false);
        Check.Contains("urgent-fix approval", refused.Problems.Single());
        PackageSafetyResult accepted = await fixture.Safety.CheckAsync(fixture.Folder, [child], [approval], cancellationToken).ConfigureAwait(false);
        Check.Equal(0, accepted.Problems.Length);
        await NewestAllowedAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task NewestAllowedAsync(CancellationToken cancellationToken)
    {
        const string old = "2026-01-01T00:00:00Z";
        const string young = "2026-06-28T00:00:00Z";
        const string harmless = """{"other":[{"url":"https://example.invalid/other","severity":3,"versions":"[1.0.0]"}]}""";
        const string holes = """{"parent":[{"url":"https://example.invalid/hole","severity":2,"versions":"[2.0.0]"},{"url":"https://example.invalid/low","severity":1,"versions":"*"}]}""";
        (string Label, string Three, string Two, string One, string Advisories, bool ThreeApproved, string? Wanted, int PassedOver, string Message)[] rows =
        [
            ("newest", old, old, old, harmless, false, "3.0.0", 0, ""),
            ("young", young, old, old, harmless, false, "2.0.0", 1, "Child 3.0.0 is under 7 days old."),
            ("young, then an indirect hole", young, old, old, holes, false, "1.5.0", 2, "Parent 2.0.0 has a high vulnerability (https://example.invalid/hole)"),
            ("approved urgent fix", young, old, old, harmless, true, "3.0.0", 0, ""),
            ("unknown date", "1900-01-01T00:00:00Z", old, old, harmless, false, "3.0.0", 0, ""),
            ("nothing left", young, young, young, harmless, false, null, 3, "Child 1.5.0 is under 7 days old."),
            ("no vulnerability answer", old, old, old, "{}", false, null, 0, ""),
        ];
        foreach (var row in rows)
        {
            using var fixture = new PackageSafetyFixture();
            RestoredPackage child = await fixture.MakeAsync("Child", ["Parent"], [], cancellationToken).ConfigureAwait(false);
            RestoredPackage parent = await fixture.MakeAsync("Parent", [], [], cancellationToken).ConfigureAwait(false);
            string[] versions = ["3.0.0", "2.0.0", "1.5.0"];
            string Leaves(string name) => string.Join(',', versions.Zip([name == "child" ? row.Three : old, name == "child" ? row.Two : old, name == "child" ? row.One : old],
                static (version, date) => $$$"""{"catalogEntry":{"@id":"https://api.nuget.org/catalog","version":"{{{version}}}","published":"{{{date}}}"}}"""));
            fixture.Feed.Advisories = row.Advisories;
            fixture.Feed.Override = path => path == "/catalog" ? PretendNuGet.Json("{}")
                : path.StartsWith("/registration/", StringComparison.Ordinal)
                    ? PretendNuGet.Json($$"""{"items":[{"lower":"1.5.0","upper":"3.0.0","items":[{{Leaves(path.Split('/')[2])}}]}]}""") : null;
            PackageApproval[] approvals = row.ThreeApproved ? [fixture.Approval(child) with { Version = "3.0.0" }] : [];
            PackageChoice choice = await fixture.Safety.ChooseNewestAsync(fixture.Folder, "child", approvals, below =>
            {
                string? version = versions.FirstOrDefault(item => below is null || PackageVersionRange.Compare(item, below) < 0);
                return Task.FromResult(version is null ? new RestoreOutcome([], ["not found"])
                    : new RestoreOutcome([child with { Version = version }, parent with { Version = version }], []));
            }, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Wanted, choice.Version, row.Label);
            Check.Equal(row.PassedOver, choice.PassedOver.Count, row.Label);
            Check.Contains(row.Message, string.Join(' ', choice.PassedOver));
            Check.Equal(row.Wanted is null, choice.Problems.Count > 0, row.Label + ": " + string.Join(' ', choice.Problems));
        }
    }

    [Test]
    private static async Task Advisory_severity_and_repaired_version_are_reported_online_and_offline(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        for (int severity = 0; severity <= 3; severity++)
        {
            fixture.Feed.Offline = false;
            fixture.Feed.Advisories = $$"""{"child":[{"url":"https://example.invalid/advisory","severity":{{severity}},"versions":"[, 1.0.1]"}]}""";
            PackageSafetyResult online = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
                .ConfigureAwait(false);
            fixture.Feed.Offline = true;
            fixture.Clock.Now = fixture.Clock.Now.AddDays(2);
            PackageSafetyResult offline = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
                .ConfigureAwait(false);
            Check.Contains("2.00 days old", offline.Notices[0]);
            Check.Equal(severity >= 2 ? 1 : 0, online.Problems.Length);
            Check.Equal(online.Problems.Length, offline.Problems.Length);
            if (severity >= 2)
            {
                Check.Contains("Repaired version: 1.0.2", offline.Problems.Single());
            }
            else
            {
                Check.Contains("Warning:", online.Notices.Single());
            }
        }
    }

    [Test(TimeoutSeconds = 90)]
    private static async Task Untrusted_vulnerability_answers_never_replace_the_saved_answer(CancellationToken cancellationToken)
    {
        const string hole = """{"child":[{"url":"https://example.invalid/hole","severity":3,"versions":"[1.0.0]"}]}""";
        const string harmless = """{"other":[{"url":"https://example.invalid/other","severity":3,"versions":"[1.0.0]"}]}""";
        (string Label, Action<PretendNuGet> Prepare, bool Trusted, string Says)[] rows =
        [
            ("zipped as nuget.org sends it", feed => feed.Override = path => path == "/base" ? PretendNuGet.Zipped(hole) : null, true, ""),
            ("offline", feed => feed.Offline = true, false, ""),
            ("broken", feed => feed.Override = path => path == "/base" ? PretendNuGet.Json("{\"child\":[{") : null, false, ""),
            ("not zipped as it claims", feed => feed.Override = path => path == "/base" ? Mislabelled(harmless) : null, false, ""),
            ("no advisories at all", feed => feed.Advisories = "{}", false, ""),
            ("a different server", feed => feed.Override = path => path switch
            {
                "/vulnerabilities" => PretendNuGet.Json("""[{"@id":"https://elsewhere.invalid/planted"}]"""),
                "/planted" => PretendNuGet.Json(harmless),
                _ => null,
            }, false, ""),
            ("too large", feed => feed.Override = path => path == "/base"
                ? PretendNuGet.Zipped(harmless + new string(' ', 40 * 1024 * 1024)) : null, false, ""),
            ("never answers", feed => feed.Silent = true, false, ""),
            ("no connection in time", feed => feed.Override = _ => throw new TaskCanceledException("The operation was canceled.", new TimeoutException()), false,
                "No connection to api.nuget.org was possible within the time limit. A firewall on this computer that asks about new programs"),
        ];
        var wrong = new List<string>();
        foreach ((string label, Action<PretendNuGet> prepare, bool trusted, string says) in rows)
        {
            using var fixture = new PackageSafetyFixture();
            RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
            string saved = Path.Combine(fixture.Folder, PackageSafety.AdvisoryFile);
            Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
            var known = new AdvisorySnapshot(fixture.Clock.Now.AddDays(-2),
                [new PackageAdvisory("Child", "https://example.invalid/saved", 2, "[1.0.0]")], []);
            await PackageJson.WriteAsync(saved, known, cancellationToken).ConfigureAwait(false);
            byte[] before = await File.ReadAllBytesAsync(saved, cancellationToken).ConfigureAwait(false);
            prepare(fixture.Feed);
            long started = Stopwatch.GetTimestamp();
            PackageSafetyResult result = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
                .ConfigureAwait(false);
            string problems = string.Join(Environment.NewLine, result.Problems);
            byte[] after = await File.ReadAllBytesAsync(saved, cancellationToken).ConfigureAwait(false);
            bool kept = before.AsSpan().SequenceEqual(after);
            if (kept == trusted || !problems.Contains(trusted ? "invalid/hole" : "invalid/saved", StringComparison.Ordinal)
                || Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(8))
            {
                wrong.Add($"{label}: kept={kept}, after {Stopwatch.GetElapsedTime(started).TotalSeconds:F1} s: {problems}");
            }

            if (trusted || label == "never answers")
            {
                continue;
            }

            File.Delete(saved);
            PackageSafetyResult without = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
                .ConfigureAwait(false);
            if (!string.Join(' ', without.Problems).Contains("no usable saved answer", StringComparison.Ordinal) || File.Exists(saved)
                || !string.Join(' ', without.Problems).Contains(says, StringComparison.Ordinal))
            {
                wrong.Add($"{label}: accepted without a saved answer");
            }
        }

        using var emptied = new PackageSafetyFixture();
        RestoredPackage harmed = await emptied.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        emptied.Feed.Offline = true;
        foreach (TimeSpan age in new[] { TimeSpan.Zero, TimeSpan.FromDays(400) })
        {
            string emptyFile = Path.Combine(emptied.Folder, PackageSafety.AdvisoryFile);
            Directory.CreateDirectory(Path.GetDirectoryName(emptyFile)!);
            await PackageJson.WriteAsync(emptyFile, new AdvisorySnapshot(emptied.Clock.Now - age, [], []), cancellationToken).ConfigureAwait(false);
            PackageSafetyResult unusable = await emptied.Safety.CheckAsync(emptied.Folder, [harmed], [emptied.Approval(harmed)], cancellationToken).ConfigureAwait(false);
            if (!string.Join(' ', unusable.Problems).Contains("no usable saved answer", StringComparison.Ordinal))
            {
                wrong.Add($"an empty saved answer of {age.TotalDays} days was trusted");
            }
        }

        Check.Equal(string.Empty, string.Join(Environment.NewLine, wrong));
    }

    private static HttpResponseMessage Mislabelled(string body)
    {
        HttpResponseMessage answer = PretendNuGet.Json(body);
        answer.Content.Headers.ContentEncoding.Add("gzip");
        return answer;
    }

    [Test]
    private static Task NuGet_ranges_handle_prereleases_and_inclusive_bounds(CancellationToken cancellationToken)
    {
        (string Range, string Version, bool Expected)[] rows =
        [
            ("(, 1.0.0)", "1.0.0-rc.10", true),
            ("(, 1.0.0)", "1.0.0", false),
            ("[1.0.0-rc.2,1.0.0-rc.10)", "1.0.0-RC.9", true),
            ("[1.0.0-rc.2,1.0.0-rc.10)", "1.0.0-rc.10", false),
            ("[1.2.3]", "1.2.3.0", true),
            ("(1.2.3,)", "1.2.3.1", true),
            ("1.2.3", "1.2.3+abc", true),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(row.Expected, PackageVersionRange.Read(row.Range).Contains(row.Version), row.Range + " " + row.Version);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Restored_files_must_match_the_approved_archive(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage child = await fixture.MakeAsync("Child", [], ["lib/net11.0/Child.dll"], cancellationToken).ConfigureAwait(false);
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(child.Archive)!, "lib", "net11.0")).FullName;
        string library = Path.Combine(directory, "Child.dll");
        child = child with { References = [library] };
        await File.WriteAllBytesAsync(library, [1, 2], cancellationToken).ConfigureAwait(false);
        PackageSafetyResult changed = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
            .ConfigureAwait(false);
        Check.Contains("differs from the package", changed.Problems.Single());
        await File.WriteAllBytesAsync(library, [4, 2], cancellationToken).ConfigureAwait(false);
        PackageSafetyResult accepted = await fixture.Safety.CheckAsync(fixture.Folder, [child], [fixture.Approval(child)], cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, accepted.Problems.Length);
    }

    [Test]
    private static async Task Malformed_and_duplicate_approvals_fail_closed(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        PackageApproval entry = fixture.Approval(child);
        string path = Path.Combine(fixture.Folder, PackageSafety.ApprovalFile);
        await PackageJson.WriteAsync(path, new[] { entry with { ApprovedAt = fixture.Clock.Now.AddMinutes(2) } }, cancellationToken).ConfigureAwait(false);
        PackageApproval[] fastClock = await PackageSafety.ReadApprovalsAsync(path, fixture.Clock.Now, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, fastClock.Length, "a colleague's slightly fast clock does not break the build");
        PackageApproval[][] cases =
        [
            [entry, entry with { Name = "CHILD" }],
            [entry with { ApprovedBy = " " }],
            [entry with { Hash = "sha512-invalid" }],
            [entry with { ApprovedAt = fixture.Clock.Now.AddDays(1) }],
            [entry with { Urgent = new UrgentPackageApproval("Pat", entry.ApprovedAt, "") }],
        ];
        foreach (string text in new[] { "", "null", "{}", "[{\"name\":", "[1]", "[{\"name\":\"Child\",\"approvedAt\":\"yesterday\"}]" })
        {
            await File.WriteAllTextAsync(path, text, cancellationToken).ConfigureAwait(false);
            try
            {
                await PackageSafety.ReadApprovalsAsync(path, fixture.Clock.Now, cancellationToken).ConfigureAwait(false);
                throw new CheckFailedException("A damaged approval list was accepted: " + text);
            }
            catch (InvalidDataException exception)
            {
                Check.Contains("agni.packages.json is damaged", exception.Message);
            }
        }

        foreach (PackageApproval[] approvals in cases)
        {
            await PackageJson.WriteAsync(path, approvals, cancellationToken).ConfigureAwait(false);
            try
            {
                await PackageSafety.ReadApprovalsAsync(path, fixture.Clock.Now, cancellationToken).ConfigureAwait(false);
                throw new CheckFailedException("An invalid approval list was accepted.");
            }
            catch (InvalidDataException exception)
            {
                Check.Contains("invalid or duplicate", exception.Message);
            }
        }
    }

    [Test]
    private static async Task Bom_lists_every_package_hash_and_license(CancellationToken cancellationToken)
    {
        using var fixture = new PackageSafetyFixture();
        RestoredPackage parent = await fixture.MakeAsync("Parent", ["Child"], ["LICENSE.txt"], cancellationToken,
            """<license type="file">LICENSE.txt</license>""").ConfigureAwait(false);
        RestoredPackage child = await fixture.MakeAsync("Child", [], [], cancellationToken).ConfigureAwait(false);
        PackageSafetyResult result = await fixture.Safety.CheckAsync(fixture.Folder, [parent, child], [fixture.Approval(parent), fixture.Approval(child)],
            cancellationToken).ConfigureAwait(false);
        string program = Path.Combine(fixture.Folder, "app.dll");
        await PackageBillOfMaterials.WriteAsync(program, "net11.0", result.Parts, cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(fixture.Folder, "app.bom.json");
        byte[] first = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        await PackageBillOfMaterials.WriteAsync(program, "net11.0", [.. result.Parts.Reverse()], cancellationToken).ConfigureAwait(false);
        byte[] second = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        Check.True(first.AsSpan().SequenceEqual(second), "the same packages give the same parts list");
        using JsonDocument bom = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
        Check.Equal("CycloneDX", bom.RootElement.GetProperty("bomFormat").GetString());
        Check.Equal("1.6", bom.RootElement.GetProperty("specVersion").GetString());
        JsonElement[] components = [.. bom.RootElement.GetProperty("components").EnumerateArray()];
        Check.Equal(2, components.Length);
        Check.Equal("Child", components[0].GetProperty("name").GetString());
        Check.Equal("1.0.0", components[0].GetProperty("version").GetString());
        Check.Equal("MIT", components[0].GetProperty("licenses")[0].GetProperty("expression").GetString());
        JsonElement fileLicense = components[1].GetProperty("licenses")[0].GetProperty("license");
        Check.Equal("LICENSE.txt", fileLicense.GetProperty("name").GetString());
        Check.Equal("BAI=", fileLicense.GetProperty("text").GetProperty("content").GetString());
        Check.Equal(Convert.ToHexStringLower(Convert.FromBase64String(child.Hash)),
            components[0].GetProperty("hashes")[0].GetProperty("content").GetString());
    }
}
