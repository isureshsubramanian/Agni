using System.Globalization;
using System.Text.Json;
using System.Xml;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Cli;

internal sealed class PackageSafety(NuGetSafetyFeed feed, TimeProvider clock, StartingPackages starting)
{
    public const string ApprovalFile = "agni.packages.json";
    public const string NeedsTerminal = "Package approval requires a terminal for input and review. Run agni add interactively and type yes to approve.";
    public const string AdvisoryFile = ".agni/nuget-advisories.json";

    private static readonly TimeSpan MinimumAge = TimeSpan.FromDays(7);

    private const int MostShownFiles = 10;

    private const int MostTriedVersions = 20;

    private static readonly TimeSpan ClockDifference = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan SavedAnswerIsRecent = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan PatienceWithSavedAnswer = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan PatienceWithoutSavedAnswer = TimeSpan.FromSeconds(20);

    public static PackageSafety Default { get; } = new(NuGetSafetyFeed.Official, TimeProvider.System, StartingPackages.Default);

    public static async Task<PackageApproval[]> ReadApprovalsAsync(string path, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        DateTimeOffset latest = now + ClockDifference;
        PackageApproval[] entries;
        try
        {
            entries = await PackageJson.ReadAsync<PackageApproval[]>(path, cancellationToken).ConfigureAwait(false) ?? throw Damaged("it holds no list");
        }
        catch (JsonException exception)
        {
            throw Damaged(string.Create(CultureInfo.InvariantCulture, $"near line {exception.LineNumber + 1} it is not a list of approvals"));
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (PackageApproval entry in entries)
        {
            if (entry is null || !PackageUses.IsPackageName(entry.Name) || !ProjectFileReader.IsExactPackageVersion(entry.Version)
                || !ValidHash(entry.Hash) || !ValidIdentity(entry.ApprovedBy) || entry.ApprovedAt == default || entry.ApprovedAt > latest
                || entry.PublishedAt > entry.ApprovedAt || (entry.PublishedAt is { Year: <= 1900 })
                || (entry.Urgent is { } urgent && (!ValidIdentity(urgent.ApprovedBy) || !ValidIdentity(urgent.Reason)
                    || urgent.ApprovedAt < entry.ApprovedAt || urgent.ApprovedAt > latest))
                || !keys.Add(PackageLock.Key(entry.Name, entry.Version)))
            {
                throw Damaged("it contains an invalid or duplicate package approval");
            }
        }

        return entries;
    }

    public async Task<PackageSafetyResult> CheckAsync(string folder, IReadOnlyList<RestoredPackage> packages,
        IReadOnlyList<PackageApproval> approvals, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        var notices = new List<string>();
        var parts = new List<PackagePart>();
        DateTimeOffset now = clock.GetUtcNow();
        var trusted = approvals.ToDictionary(static entry => PackageLock.Key(entry.Name, entry.Version), StringComparer.Ordinal);
        var unapproved = new List<RestoredPackage>();
        foreach (RestoredPackage package in packages)
        {
            StartingPackage? listed = starting.Find(package.Name, package.Version);
            if (listed is not null && !Matches(package, listed.Hash))
            {
                problems.Add(StartingHashProblem(package));
            }
            else if (!trusted.TryGetValue(PackageLock.Key(package.Name, package.Version), out PackageApproval? approval))
            {
                if (listed is null)
                {
                    unapproved.Add(package);
                }
                else if (NeedsUrgent(listed.PublishedAt, now))
                {
                    problems.Add(YoungProblem(package));
                }
            }
            else if (!Matches(package, approval.Hash))
            {
                problems.Add($"{DiagnosticCodes.PackageHashChanged.Code}: {package.Name} {package.Version} has a different content hash than {ApprovalFile} records.");
            }
            else if (NeedsUrgent(approval.PublishedAt, now) && approval.Urgent is null)
            {
                problems.Add(YoungProblem(package));
            }
        }

        if (unapproved.Count > 0)
        {
            RestoredPackage root = packages.FirstOrDefault(package => !packages.Any(other =>
                other.Dependencies.Contains(package.Name, StringComparer.OrdinalIgnoreCase))) ?? packages[0];
            problems.Add($"{(unapproved.Count == 1 ? "This package is" : "These packages are")} not approved in {ApprovalFile}: "
                + $"{string.Join(", ", unapproved.Select(static package => package.Name + " " + package.Version))}. "
                + $"A person must review them once: run 'agni add {root.Name} --version {root.Version}' at a terminal, then commit {ApprovalFile}.");
        }

        await InspectAsync(folder, packages, problems, notices, parts, cancellationToken).ConfigureAwait(false);
        return new([.. problems], [.. notices], [.. approvals], [.. parts]);
    }

    public async Task<PackageSafetyResult> ApproveAsync(string folder, IReadOnlyList<RestoredPackage> packages,
        IReadOnlyList<ProjectPackage> direct, IReadOnlyList<PackageApproval> previous, TextReader? terminal, TextWriter display,
        CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        var notices = new List<string>();
        var parts = new List<PackagePart>();
        var approvals = previous.ToDictionary(static entry => PackageLock.Key(entry.Name, entry.Version), StringComparer.Ordinal);
        await InspectAsync(folder, packages, problems, notices, parts, cancellationToken).ConfigureAwait(false);
        foreach (string notice in notices)
        {
            await display.WriteLineAsync(notice.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        var pending = new List<(RestoredPackage Package, PackagePublication Publication)>();
        DateTimeOffset now = clock.GetUtcNow();
        var directNames = direct.Select(static package => package.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (RestoredPackage package in packages.OrderBy(static package => package.Name, StringComparer.OrdinalIgnoreCase))
        {
            var description = new PackagePublication(null, "unavailable from this source");
            approvals.TryGetValue(PackageLock.Key(package.Name, package.Version), out PackageApproval? existing);
            if (existing is not null && !Matches(package, existing.Hash))
            {
                problems.Add($"{DiagnosticCodes.PackageHashChanged.Code}: {package.Name} {package.Version} has a different content hash than {ApprovalFile} records.");
                continue;
            }

            StartingPackage? listed = starting.Find(package.Name, package.Version);
            if (listed is not null && !Matches(package, listed.Hash))
            {
                problems.Add(StartingHashProblem(package));
                continue;
            }

            if (listed is not null)
            {
                description = new(listed.PublishedAt, "not looked up (on Agni's starting list)");
            }
            else if (problems.Count == 0)
            {
                try
                {
                    description = await feed.PublicationAsync(package, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (NuGetSafetyFeed.Unavailable(exception, cancellationToken))
                {
                    description = new(null, "unavailable from this source");
                }
            }

            DateTimeOffset? published = existing?.PublishedAt ?? description.PublishedAt;
            if (published > now)
            {
                published = null;
            }

            string age = published is { } date ? string.Create(CultureInfo.InvariantCulture, $"{(now - date).TotalDays:F2} days") : "unknown";
            string kind = directNames.Contains(package.Name) ? "direct" : "indirect";
            string owner = Printable(description.Owner);
            string source = await ShownSourceAsync(package, cancellationToken).ConfigureAwait(false);
            string dependencies = package.Dependencies.Count == 0 ? "none" : string.Join(", ", package.Dependencies);
            await display.WriteLineAsync($"{package.Name} {package.Version} ({kind}), age {age}, owner {owner}, dependencies {dependencies}, sha512-{package.Hash}, source {source}".AsMemory(),
                cancellationToken).ConfigureAwait(false);
            if (parts.FirstOrDefault(part => ReferenceEquals(part.Package, package)) is { BuildFiles.Count: > 0 } brings)
            {
                await display.WriteLineAsync(IgnoredFiles(brings).AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            if ((existing is null && listed is null) || (NeedsUrgent(published, now) && existing?.Urgent is null))
            {
                pending.Add((package, description with { PublishedAt = published }));
            }
        }

        if (problems.Count > 0)
        {
            return new([.. problems], [.. notices], [], []);
        }

        if (pending.Count == 0 && packages.All(package => starting.Find(package.Name, package.Version) is not null))
        {
            return new([], [.. notices], [.. previous], [.. parts]);
        }

        if (terminal is null)
        {
            return new([NeedsTerminal], [.. notices], [], []);
        }

        if (!string.Equals(await AskAsync("Type yes to approve this package graph.", terminal, display, cancellationToken).ConfigureAwait(false), "yes", StringComparison.Ordinal))
        {
            return new(["Package approval was declined."], [.. notices], [], []);
        }

        if (pending.Count > 0)
        {
            string? approver = await AskAsync("Enter the approver's name.", terminal, display, cancellationToken).ConfigureAwait(false);
            if (!ValidIdentity(approver))
            {
                return new(["A named approver is required."], [.. notices], [], []);
            }

            foreach ((RestoredPackage package, PackagePublication publication) in pending)
            {
                DateTimeOffset approvedAt = clock.GetUtcNow();
                UrgentPackageApproval? urgent = null;
                if (NeedsUrgent(publication.PublishedAt, approvedAt))
                {
                    string? reason = await AskAsync($"{package.Name} {package.Version} is under 7 days old or its age is unverified. Enter the urgent fix reason.",
                        terminal, display, cancellationToken).ConfigureAwait(false);
                    if (!ValidIdentity(reason) || !string.Equals(await AskAsync("Type yes to record a separate urgent-fix approval.",
                        terminal, display, cancellationToken).ConfigureAwait(false), "yes", StringComparison.Ordinal))
                    {
                        return new(["The separate urgent-fix approval was declined."], [.. notices], [], []);
                    }

                    urgent = new UrgentPackageApproval(approver!, clock.GetUtcNow(), reason!);
                }

                approvals[PackageLock.Key(package.Name, package.Version)] = new PackageApproval(package.Name, package.Version,
                    "sha512-" + package.Hash, approver!, approvedAt, publication.PublishedAt, urgent);
            }
        }

        return new([], [.. notices], [.. approvals.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Value)], [.. parts]);
    }

    public async Task<PackageChoice> ChooseNewestAsync(string folder, string name, IReadOnlyList<PackageApproval> approvals,
        Func<string?, Task<RestoreOutcome>> newestBelow, CancellationToken cancellationToken)
    {
        var passedOver = new List<string>();
        string? below = null;
        for (int attempt = 0; attempt < MostTriedVersions; attempt++)
        {
            RestoreOutcome outcome = await newestBelow(below).ConfigureAwait(false);
            if (outcome.Problems.Count > 0)
            {
                return new(null, passedOver, outcome.Problems);
            }

            string? version = outcome.Packages.FirstOrDefault(package => string.Equals(package.Name, name, StringComparison.OrdinalIgnoreCase))?.Version;
            if (!ProjectFileReader.IsExactPackageVersion(version) || version!.Contains('-', StringComparison.Ordinal)
                || (below is not null && PackageVersionRange.Compare(version, below) >= 0))
            {
                return new(null, passedOver, []);
            }

            var problems = new List<string>();
            List<string> reasons = await SeriousHolesAsync(folder, outcome.Packages, problems, [], cancellationToken).ConfigureAwait(false);
            if (problems.Count > 0)
            {
                return new(null, passedOver, problems);
            }

            if (reasons.Count == 0)
            {
                reasons = await YoungPackagesAsync(outcome.Packages, approvals, cancellationToken).ConfigureAwait(false);
            }

            if (reasons.Count == 0)
            {
                return new(version, passedOver, []);
            }

            passedOver.Add($"{name} {version} was passed over. {string.Join(' ', reasons)}");
            below = version;
        }

        return new(null, passedOver, [$"The newest {MostTriedVersions} stable versions of '{name}' cannot be used. Choose one with --version."]);
    }

    private async Task<List<string>> YoungPackagesAsync(IReadOnlyList<RestoredPackage> packages, IReadOnlyList<PackageApproval> approvals,
        CancellationToken cancellationToken)
    {
        var young = new List<string>();
        foreach (RestoredPackage package in packages)
        {
            string key = PackageLock.Key(package.Name, package.Version);
            if (approvals.Any(entry => PackageLock.Key(entry.Name, entry.Version) == key))
            {
                continue;
            }

            DateTimeOffset? published = starting.Find(package.Name, package.Version)?.PublishedAt;
            try
            {
                published ??= (await feed.PublicationAsync(package, cancellationToken).ConfigureAwait(false)).PublishedAt;
            }
            catch (Exception exception) when (NuGetSafetyFeed.Unavailable(exception, cancellationToken))
            {
                continue;
            }

            if (published is { } date && NeedsUrgent(date, clock.GetUtcNow()))
            {
                young.Add($"{package.Name} {package.Version} is under 7 days old.");
            }
        }

        return young;
    }

    private async Task InspectAsync(string folder, IReadOnlyList<RestoredPackage> packages, List<string> problems, List<string> notices,
        List<PackagePart> parts, CancellationToken cancellationToken)
    {
        foreach (RestoredPackage package in packages)
        {
            if (!PackageUses.IsPackageName(package.Name))
            {
                problems.Add($"The package '{Escaped(package.Name)}' was refused. A package name may use only English letters, digits, dots, dashes and underscores, because other letters can imitate a different package.");
                continue;
            }

            try
            {
                using PackageFiles files = await PackageFiles.ReadAsync(package, cancellationToken).ConfigureAwait(false);
                parts.Add(new PackagePart(package, files.License, files.BuildFiles));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or XmlException or InvalidOperationException)
            {
                problems.Add(Printable($"{package.Name} {package.Version} was refused. {exception.Message}"));
            }
        }

        if (packages.Count > 0 && problems.Count == 0)
        {
            problems.AddRange(await SeriousHolesAsync(folder, packages, problems, notices, cancellationToken).ConfigureAwait(false));
        }
    }

    private async Task<List<string>> SeriousHolesAsync(string folder, IReadOnlyList<RestoredPackage> packages, List<string> problems,
        List<string> notices, CancellationToken cancellationToken)
    {
        var holes = new List<string>();
        AdvisorySnapshot? snapshot = await AnswerAsync(Path.Combine(folder, AdvisoryFile), packages, problems, notices, cancellationToken)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return holes;
        }

        var advisories = snapshot.Advisories.ToLookup(static item => item.Name, StringComparer.OrdinalIgnoreCase);
        foreach (RestoredPackage package in packages)
        {
            PackageAdvisory[] relevant = [.. advisories[package.Name]];
            foreach (PackageAdvisory advisory in relevant.Where(item => PackageVersionRange.Read(item.Versions).Contains(package.Version)))
            {
                string severity = advisory.Severity switch { 0 => "low", 1 => "moderate", 2 => "high", _ => "critical" };
                string message = $"{package.Name} {package.Version} has a {severity} vulnerability ({advisory.Url}).";
                if (advisory.Severity >= 2)
                {
                    holes.Add(message + " " + RepairedVersion(package, advisory, relevant, snapshot));
                }
                else
                {
                    notices.Add("Warning: " + message);
                }
            }
        }

        return holes;
    }

    private async Task<AdvisorySnapshot?> AnswerAsync(string path, IReadOnlyList<RestoredPackage> packages, List<string> problems,
        List<string> notices, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.GetUtcNow();
        (AdvisorySnapshot? saved, string savedProblem) = await ReadSavedAsync(path, now, cancellationToken).ConfigureAwait(false);
        if (saved is not null && now - saved.CheckedAt < SavedAnswerIsRecent && !NamesSeriousHole(saved, packages))
        {
            return saved;
        }

        AdvisorySnapshot fresh;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(saved is null ? PatienceWithoutSavedAnswer : PatienceWithSavedAnswer);
            fresh = await feed.AdvisoriesAsync(packages, now, limit.Token).ConfigureAwait(false);
            Validate(fresh, now);
        }
        catch (Exception exception) when (NuGetSafetyFeed.Unavailable(exception, cancellationToken) || exception is UnauthorizedAccessException)
        {
            if (saved is null)
            {
                problems.Add("The official NuGet vulnerability data could not be refreshed and no usable saved answer exists. "
                    + $"{exception.Message} {savedProblem} Connect to the internet and run the command again.");
                return null;
            }

            notices.Add(string.Create(CultureInfo.InvariantCulture,
                $"Using saved NuGet vulnerability data checked {saved.CheckedAt:u} ({(now - saved.CheckedAt).TotalDays:F2} days old)."));
            return saved;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await PackageJson.WriteAsync(path, fresh, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            notices.Add($"Warning: The fresh NuGet vulnerability answer could not be saved. {exception.Message}");
        }

        return fresh;
    }

    private static async Task<(AdvisorySnapshot? Saved, string Problem)> ReadSavedAsync(string path, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            AdvisorySnapshot saved = await PackageJson.ReadAsync<AdvisorySnapshot>(path, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("There is no saved vulnerability answer.");
            Validate(saved, now);
            return (saved, string.Empty);
        }
        catch (Exception exception) when (NuGetSafetyFeed.Unavailable(exception, cancellationToken) || exception is UnauthorizedAccessException)
        {
            return (null, exception.Message);
        }
    }

    private static bool NamesSeriousHole(AdvisorySnapshot snapshot, IReadOnlyList<RestoredPackage> packages) =>
        snapshot.Advisories.Any(item => item.Severity >= 2 && packages.Any(package =>
            string.Equals(item.Name, package.Name, StringComparison.OrdinalIgnoreCase)
            && PackageVersionRange.Read(item.Versions).Contains(package.Version)));

    private static string RepairedVersion(RestoredPackage package, PackageAdvisory advisory, PackageAdvisory[] relevant, AdvisorySnapshot snapshot)
    {
        PackageVersionRange[] ranges = [.. relevant.Where(item => item.Severity >= 2
            || string.Equals(item.Url, advisory.Url, StringComparison.Ordinal)).Select(static item => PackageVersionRange.Read(item.Versions))];
        string[] known = snapshot.AvailableVersions.GetValueOrDefault(package.Name.ToLowerInvariant()) ?? [];
        string? fixedVersion = known.Where(version => PackageVersionRange.Compare(version, package.Version) > 0
            && ranges.All(range => !range.Contains(version)))
            .Order(Comparer<string>.Create(PackageVersionRange.Compare)).FirstOrDefault();
        if (fixedVersion is not null)
        {
            return $"Repaired version: {fixedVersion}.";
        }

        if (known.Length == 0 && PackageVersionRange.Read(advisory.Versions) is { Upper: { } upper, IncludeUpper: false }
            && ranges.All(range => !range.Contains(upper)))
        {
            return $"Repaired version indicated by the advisory: {upper}.";
        }

        return "No repaired version was found in the available data.";
    }

    private static void Validate(AdvisorySnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.CheckedAt == default || snapshot.CheckedAt > now || snapshot.Advisories is not { Length: > 0 } || snapshot.AvailableVersions is null)
        {
            throw new InvalidDataException("Invalid saved NuGet vulnerability data.");
        }

        foreach (PackageAdvisory item in snapshot.Advisories)
        {
            if (item is null || !PackageUses.IsPackageName(item.Name) || item.Severity is < 0 or > 3 || string.IsNullOrWhiteSpace(item.Versions)
                || !Uri.TryCreate(item.Url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "http"))
            {
                throw new InvalidDataException("Invalid package advisory.");
            }

            PackageVersionRange.Read(item.Versions);
        }

        foreach (string[] versions in snapshot.AvailableVersions.Values)
        {
            if (versions is null)
            {
                throw new InvalidDataException("Invalid list of repaired versions.");
            }

            foreach (string version in versions)
            {
                if (string.IsNullOrWhiteSpace(version))
                {
                    throw new InvalidDataException("Invalid repaired version.");
                }

                PackageVersionRange.Compare(version, version);
            }
        }
    }

    private static bool NeedsUrgent(DateTimeOffset? publication, DateTimeOffset now) =>
        publication is null || now - publication.Value < MinimumAge;

    private static bool Matches(RestoredPackage package, string hash) => string.Equals(hash, "sha512-" + package.Hash, StringComparison.Ordinal);

    private static string StartingHashProblem(RestoredPackage package) =>
        $"{DiagnosticCodes.PackageHashChanged.Code}: {package.Name} {package.Version} has a different content hash than Agni's starting list records.";

    private static string YoungProblem(RestoredPackage package) =>
        $"{package.Name} {package.Version} is under 7 days old or its age is unverified. A separate urgent-fix approval is required.";

    private static string IgnoredFiles(PackagePart part)
    {
        string shown = string.Join(", ", part.BuildFiles.Take(MostShownFiles));
        string more = part.BuildFiles.Count > MostShownFiles
            ? string.Create(CultureInfo.InvariantCulture, $" and {part.BuildFiles.Count - MostShownFiles} more") : string.Empty;
        return Printable($"  {part.Package.Name} brings files for other build tools: {shown}{more}. Agni ignores them and never runs them, so the package may need extra steps to work.");
    }

    private static InvalidDataException Damaged(string reason) =>
        new($"{ApprovalFile} is damaged: {reason}. Restore it from version control, or delete it and have a person approve the packages again with agni add.");

    private static async Task<string> ShownSourceAsync(RestoredPackage package, CancellationToken cancellationToken)
    {
        string? source;
        try
        {
            source = await NuGetSafetyFeed.SourceAsync(package, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (NuGetSafetyFeed.Unavailable(exception, cancellationToken) || exception is UnauthorizedAccessException)
        {
            source = null;
        }

        return string.IsNullOrWhiteSpace(source) ? "unknown"
            : Printable(Uri.TryCreate(source, UriKind.Absolute, out Uri? address) && !address.IsFile
                ? address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : source);
    }

    private static string Escaped(string name) => string.Concat(name.Select(static character =>
        char.IsAscii(character) && !char.IsControl(character) ? character.ToString() : string.Create(CultureInfo.InvariantCulture, $"\\u{(int)character:x4}")));

    private static string Printable(string text) => new([.. text.Select(static character => char.IsControl(character) ? ' ' : character)]);

    private static bool ValidIdentity(string? text) => !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);

    private static bool ValidHash(string? hash)
    {
        Span<byte> bytes = stackalloc byte[64];
        return hash is { Length: 95 } && hash.StartsWith("sha512-", StringComparison.Ordinal)
            && Convert.TryFromBase64String(hash[7..], bytes, out int length) && length == bytes.Length;
    }

    private static async Task<string?> AskAsync(string prompt, TextReader terminal, TextWriter display, CancellationToken cancellationToken)
    {
        await display.WriteLineAsync(prompt.AsMemory(), cancellationToken).ConfigureAwait(false);
        await display.FlushAsync(cancellationToken).ConfigureAwait(false);
        return (await Task.Run(async () => await terminal.ReadLineAsync(cancellationToken).ConfigureAwait(false), cancellationToken)
            .WaitAsync(cancellationToken).ConfigureAwait(false))?.Trim();
    }
}
