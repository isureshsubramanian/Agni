using System.Net;
using System.Net.Security;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Dotnet;
using AgniWatch.Live;
using AgniWatch.Reader;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Dotnet;

internal static partial class DotnetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static string ReleasesJson(string latest, params (string Version, string Date, bool Security, string[] Cves)[] entries)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter json = new(stream))
        {
            json.WriteStartObject();
            json.WriteString("channel-version", "11.0");
            json.WriteString("latest-release", latest);
            json.WriteString("latest-release-date", entries.Length > 0 ? entries[0].Date : "2026-12-20");
            json.WriteStartArray("releases");
            foreach ((string version, string date, bool security, string[] cves) in entries)
            {
                json.WriteStartObject();
                json.WriteString("release-version", version);
                json.WriteString("release-date", date);
                json.WriteBoolean("security", security);
                json.WriteStartArray("cve-list");
                foreach (string cve in cves)
                {
                    json.WriteStartObject();
                    json.WriteString("cve-id", cve);
                    json.WriteString("cve-url", "https://example.invalid/" + cve);
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Test]
    private static async Task The_download_checks_address_redirects_size_time_headers_and_certificate(CancellationToken cancellationToken)
    {
        using SocketsHttpHandler real = DotnetFeed.CreateHandler();
        Check.Equal(false, real.AllowAutoRedirect, "redirects must be checked one by one");
        Check.Equal(false, real.UseCookies, "cookies must not be sent");
        Check.True(real.SslOptions.RemoteCertificateValidationCallback is not null, "certificate check must be active");
        Check.True(DotnetFeed.IsTrustedCertificate(SslPolicyErrors.None), "clean certificate must be trusted");
        foreach (SslPolicyErrors bad in new[] { SslPolicyErrors.RemoteCertificateChainErrors, SslPolicyErrors.RemoteCertificateNameMismatch, SslPolicyErrors.RemoteCertificateNotAvailable })
        {
            Check.Equal(false, DotnetFeed.IsTrustedCertificate(bad), bad.ToString());
            Check.Equal(false, real.SslOptions.RemoteCertificateValidationCallback!(new object(), null, null, bad), bad.ToString());
        }

        Uri feed = DotnetCheck.FeedUri(new Version(11, 0, 1));
        Check.Equal("https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json", feed.AbsoluteUri);
        Check.Equal("https://builds.dotnet.microsoft.com/dotnet/release-metadata/12.0/releases.json", DotnetCheck.FeedUri(new Version(12, 0, 0)).AbsoluteUri);

        List<string> sentHeaders = [];
        List<HttpMethod> sentMethods = [];
        using FakeHandler goodHandler = new((request, _) =>
        {
            sentMethods.Add(request.Method);
            sentHeaders.AddRange(request.Headers.Select(static h => h.Key));
            if (request.RequestUri!.AbsolutePath.EndsWith("/releases.json", StringComparison.Ordinal))
            {
                HttpResponseMessage redirect = new(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("/dotnet/release-metadata/11.0/moved.json", UriKind.Relative);
                return Task.FromResult(redirect);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{}")]) });
        });
        string downloaded = await DotnetFeed.DownloadAsync(feed, goodHandler, TimeProvider.System, cancellationToken);
        Check.Equal("{}", downloaded);
        Check.True(sentMethods.All(static m => m == HttpMethod.Get), "only plain GET");
        Check.Equal(0, sentHeaders.Count, "no extra headers sent");

        using FakeHandler maxHandler = new((_, _) =>
        {
            byte[] exact = new byte[20 * 1024 * 1024];
            exact.AsSpan().Fill((byte)' ');
            exact[0] = (byte)'{';
            exact[^1] = (byte)'}';
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(exact) });
        });
        string maxResult = await DotnetFeed.DownloadAsync(feed, maxHandler, TimeProvider.System, cancellationToken);
        Check.Equal(20 * 1024 * 1024, maxResult.Length);

        (string Name, Uri Start, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Answer, string Expected)[] badCases =
        [
            ("http scheme", new Uri("http://builds.dotnet.microsoft.com/releases.json"), static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)), "Only HTTPS"),
            ("user info", new Uri("https://user@builds.dotnet.microsoft.com/releases.json"), static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)), "Only HTTPS"),
            ("redirect to other host", feed, static (_, _) => Task.FromResult(Redirect("https://evil.example/releases.json")), "another address"),
            ("redirect to http", feed, static (_, _) => Task.FromResult(Redirect("http://builds.dotnet.microsoft.com/releases.json")), "without HTTPS"),
            ("redirect to other port", feed, static (_, _) => Task.FromResult(Redirect("https://builds.dotnet.microsoft.com:8443/releases.json")), "another address"),
            ("redirect with userinfo", feed, static (_, _) => Task.FromResult(Redirect("https://user@builds.dotnet.microsoft.com/releases.json")), "another address"),
            ("redirect without location", feed, static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)), "without an address"),
            ("too many redirects", feed, static (_, _) => Task.FromResult(Redirect("https://builds.dotnet.microsoft.com/next")), "too many times"),
            ("http 404", feed, static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)), "status 404"),
            ("content length over 20 MB", feed, static (_, _) =>
            {
                HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StreamContent(Stream.Null) };
                response.Content.Headers.ContentLength = 20 * 1024 * 1024 + 1;
                return Task.FromResult(response);
            }, "larger than 20 MB"),
            ("streamed body over 20 MB", feed, static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[20 * 1024 * 1024 + 1]) }), "larger than 20 MB"),
            ("invalid utf8", feed, static (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xFE]) }), "UTF-8"),
        ];

        foreach ((string name, Uri start, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer, string expected) in badCases)
        {
            using FakeHandler handler = new(answer);
            string error = await RefusalAsync(() => DotnetFeed.DownloadAsync(start, handler, TimeProvider.System, cancellationToken));
            Check.True(error.Contains(expected, StringComparison.Ordinal), $"{name}: expected '{expected}' in '{error}'");
        }

        StepClock timeoutClock = new(Now);
        using FakeHandler slowHandler = new(async (_, token) =>
        {
            timeoutClock.Advance(TimeSpan.FromSeconds(31));
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        string timeoutError = await RefusalAsync(() => DotnetFeed.DownloadAsync(feed, slowHandler, timeoutClock, cancellationToken));
        Check.Contains("30 seconds", timeoutError);
    }

    [Test]
    private static Task The_list_is_judged_and_bad_or_old_lists_are_never_safe(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string usual = ReleasesJson("11.0.3",
            ("11.0.3", "2026-12-20", false, []),
            ("11.0.2", "2026-12-10", true, ["CVE-2026-99002"]),
            ("11.0.1", "2026-11-10", true, ["CVE-2026-99001"]),
            ("11.0.0", "2026-10-10", false, []));

        (string Name, string Version, string Json, DotnetStatus ExpectedStatus, string? ExpectedNewer, string[] ExpectedCves)[] rows =
        [
            ("latest is safe", "11.0.3", usual, DotnetStatus.Safe, "11.0.3", []),
            ("only non-security newer is safe", "11.0.2", usual, DotnetStatus.Safe, "11.0.3", []),
            ("one security update newer", "11.0.1", usual, DotnetStatus.UpdateNeeded, "11.0.3", ["CVE-2026-99002"]),
            ("two security updates newer", "11.0.0", usual, DotnetStatus.UpdateNeeded, "11.0.3", ["CVE-2026-99002", "CVE-2026-99001"]),
            ("prerelease ignored", "11.0.1", ReleasesJson("11.0.1", ("11.0.2-rc.1", "2026-12-22", true, ["CVE-2026-99009"]), ("11.0.1", "2026-12-10", false, [])), DotnetStatus.Safe, "11.0.1", []),
            ("damaged json", "11.0.1", "{", DotnetStatus.Unknown, null, []),
            ("not an object", "11.0.1", "[]", DotnetStatus.Unknown, null, []),
            ("empty releases", "11.0.1", """{"channel-version":"11.0","releases":[]}""", DotnetStatus.Unknown, null, []),
            ("missing releases", "11.0.1", """{"channel-version":"11.0"}""", DotnetStatus.Unknown, null, []),
            ("wrong channel version", "11.0.1", ReleasesJson("11.0.1", ("11.0.1", "2026-12-10", false, [])).Replace("\"11.0\"", "\"10.0\"", StringComparison.Ordinal), DotnetStatus.Unknown, null, []),
            ("release for another version", "11.0.1", ReleasesJson("10.0.5", ("10.0.5", "2026-12-10", false, [])), DotnetStatus.Unknown, null, []),
            ("list older than current version", "11.0.4", usual, DotnetStatus.Unknown, null, []),
            ("list too old by date", "11.0.1", ReleasesJson("11.0.1", ("11.0.1", "2026-06-01", false, [])), DotnetStatus.Unknown, null, []),
            ("list in the future", "11.0.1", ReleasesJson("11.0.1", ("11.0.1", "2027-01-10", false, [])), DotnetStatus.Unknown, null, []),
            ("missing security flag", "11.0.1", """{"channel-version":"11.0","releases":[{"release-version":"11.0.1","release-date":"2026-12-10"}]}""", DotnetStatus.Unknown, null, []),
            ("security without cve list", "11.0.1", """{"channel-version":"11.0","releases":[{"release-version":"11.0.1","release-date":"2026-12-10","security":true}]}""", DotnetStatus.Unknown, null, []),
            ("cve with escape sequence", "11.0.1", ReleasesJson("11.0.2", ("11.0.2", "2026-12-10", true, ["CVE-2026-\u001b[2J"])), DotnetStatus.Unknown, null, []),
            ("bad version string", "11.0", usual, DotnetStatus.Unknown, null, []),
            ("newest release cut off", "11.0.1", ReleasesJson("11.0.5", ("11.0.1", "2026-12-10", false, [])), DotnetStatus.Unknown, null, []),
            ("problems without the flag", "11.0.1", ReleasesJson("11.0.2", ("11.0.2", "2026-12-10", false, ["CVE-2026-99003"]), ("11.0.1", "2026-11-10", false, [])), DotnetStatus.UpdateNeeded, "11.0.2", ["CVE-2026-99003"]),
            ("own version missing", "11.0.4", ReleasesJson("11.0.9", ("11.0.9", "2026-12-10", false, [])), DotnetStatus.Unknown, null, []),
            ("a release between is missing", "11.0.1", ReleasesJson("11.0.3", ("11.0.3", "2026-12-10", false, []), ("11.0.1", "2026-11-10", false, [])), DotnetStatus.Unknown, null, []),
            ("no longer supported", "11.0.3", usual.Replace("\"releases\"", "\"support-phase\":\"eol\",\"releases\"", StringComparison.Ordinal), DotnetStatus.UpdateNeeded, "11.0.3", []),
            ("support ended by date", "11.0.3", usual.Replace("\"releases\"", "\"eol-date\":\"2026-12-01\",\"releases\"", StringComparison.Ordinal), DotnetStatus.UpdateNeeded, "11.0.3", []),
            ("no channel", "11.0.3", usual.Replace("\"channel-version\":\"11.0\",", "", StringComparison.Ordinal), DotnetStatus.Unknown, null, []),
            ("two lists in one", "11.0.3", usual.Replace("\"releases\"", "\"releases\":[],\"releases\"", StringComparison.Ordinal), DotnetStatus.Unknown, null, []),
            ("a preview", "11.0.0-rc.1", usual, DotnetStatus.Unknown, null, []),
        ];

        foreach ((string name, string version, string json, DotnetStatus expectedStatus, string? expectedNewer, string[] expectedCves) in rows)
        {
            DotnetCheckResult result = DotnetList.Judge(json, version, Now);
            Check.Equal(expectedStatus, result.Status, name);
            Check.Equal(expectedNewer, result.NewerVersion, name);
            Check.SameItems(expectedCves, result.Cves, name);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task The_last_good_answer_is_private_and_tells_when_a_check_is_due(CancellationToken cancellationToken)
    {
        using Place place = new();
        StepClock clock = new(Now);
        int calls = 0;
        string safeList = ReleasesJson("11.0.1", ("11.0.1", "2026-12-10", false, []));
        DotnetCheck check = new(place.Folder, clock, (_, _) =>
        {
            calls++;
            return Task.FromResult(safeList);
        });

        Check.True(check.Last("11.0.1") is null, "no cache yet");
        DotnetCheckResult first = await check.CheckDailyAsync("11.0.1", cancellationToken);
        Check.Equal(DotnetStatus.Safe, first.Status);
        Check.Equal(1, calls);
        Check.Equal(false, first.FromCache, "first check is live");

        string savedFile = Path.Combine(place.Folder, "dotnet", "last.json");
        Check.True(File.Exists(savedFile), "cache file created");
        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(place.Folder, "dotnet")));
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(savedFile));
        }

        clock.Advance(TimeSpan.FromHours(12));
        DotnetCheckResult? freshCache = check.Last("11.0.1");
        Check.True(freshCache is { CheckDue: false, Status: DotnetStatus.Safe }, "cache is not due before one day");
        DotnetCheckResult skipped = await check.CheckDailyAsync("11.0.1", cancellationToken);
        Check.Equal(1, calls, "no second check within a day");
        Check.True(skipped.FromCache, "daily check uses fresh cache");

        Check.True(check.Last("11.0.2") is null, "cache for another version is not reused");

        clock.Advance(TimeSpan.FromHours(12));
        DotnetCheckResult? dueCache = check.Last("11.0.1");
        Check.True(dueCache is { CheckDue: true }, "cache is due after one day");
        await check.CheckDailyAsync("11.0.1", cancellationToken);
        Check.Equal(2, calls, "new check runs after one day");

        clock.Advance(TimeSpan.FromDays(3));
        DotnetCheck offline = new(place.Folder, clock, static (_, _) => throw new HttpRequestException("offline"));
        DotnetCheckResult cached = await offline.CheckAsync("11.0.1", cancellationToken);
        Check.Equal(DotnetStatus.Safe, cached.Status);
        Check.True(cached.FromCache, "offline check falls back to cache");
        Check.Contains("could not be read", cached.Problem);

        clock.Advance(TimeSpan.FromDays(30));
        Check.True(offline.Last("11.0.1") is null, "too old cache is not trusted");
        DotnetCheckResult expired = await offline.CheckAsync("11.0.1", cancellationToken);
        Check.Equal(DotnetStatus.Unknown, expired.Status);

        if (!OperatingSystem.IsWindows())
        {
            await check.CheckAsync("11.0.1", cancellationToken);
            File.SetUnixFileMode(savedFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Check.True(check.Last("11.0.1") is null, "world/group-readable cache must be refused");
            Check.Contains("chmod 600", check.CacheProblem);
            File.SetUnixFileMode(savedFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            File.Delete(savedFile);
            string target = Path.Combine(place.Folder, "other.json");
            await File.WriteAllTextAsync(target, "{}", cancellationToken);
            File.CreateSymbolicLink(savedFile, target);
            Check.True(check.Last("11.0.1") is null, "symlink cache must be refused on read");
            Check.Contains("not be links", check.CacheProblem);
            await check.CheckAsync("11.0.1", cancellationToken);
            Check.Contains("not be links", check.CacheProblem);
        }
    }

    [Test]
    private static async Task The_website_records_its_dotnet_version_and_old_live_files_still_read(CancellationToken cancellationToken)
    {
        using Place place = new();
        LiveFolder live = new(place.Folder);
        LiveMeter meter = new(["GET /hello"], new LiveTarget(100, 99), "0.2.0", TimeProvider.System);
        LiveState state = meter.Now(true, false);
        Check.Equal(Environment.Version.ToString(), state.Dotnet);
        Check.True(live.Write(state), "live state writes cleanly");
        Check.Equal(Environment.Version.ToString(), live.ReadState()?.Dotnet);

        string json = await File.ReadAllTextAsync(Path.Combine(place.Folder, "live", "now.json"), cancellationToken);
        string withoutDotnet = json.Replace($",\"dotnet\":\"{Environment.Version}\"", "", StringComparison.Ordinal);
        Check.DoesNotContain("\"dotnet\"", withoutDotnet);
        await File.WriteAllTextAsync(Path.Combine(place.Folder, "live", "now.json"), withoutDotnet, cancellationToken);
        LiveState? oldState = live.ReadState();
        Check.True(oldState is { Version: "0.2.0", Dotnet: null }, "old live file without dotnet still reads");

        await using (FileEventLog log = new(place.Folder, "0.2.0"))
        {
            log.Write(new Happening(Events.Started) { Detail = $"Agni.Web {LibraryVersion.Text}, .NET {Environment.Version}" });
        }

        LogReader reader = new(place.Folder, "0.2.0", new StepClock(Now), worldTime: false);
        string own = Environment.Version.ToString();
        string safe = ReleasesJson(own, (own, "2026-12-20", false, []));
        LogAnswer answer = await reader.DotnetAsync((_, _) => Task.FromResult(safe), cancellationToken);
        Check.True(answer.Found, "dotnet version found from start event in security log");
        Check.Contains(Environment.Version.ToString(), answer.Title);
    }

    [Test]
    private static async Task Agniwatch_dotnet_answers_in_plain_words_and_json(CancellationToken cancellationToken)
    {
        string safeJson = ReleasesJson("11.0.1", ("11.0.1", "2026-12-20", false, []));
        string updateJson = ReleasesJson("11.0.3",
            ("11.0.3", "2026-12-20", false, []),
            ("11.0.2", "2026-12-10", true, ["CVE-2026-99002", "CVE-2026-99003"]),
            ("11.0.1", "2026-11-10", false, []));

        (string Name, string Version, Func<Uri, CancellationToken, Task<string>> Fetch, bool CacheFirst, int DaysLater, bool ExpectedFound, string[] Parts)[] rows =
        [
            ("safe", "11.0.1", (_, _) => Task.FromResult(safeJson), false, 0, true, ["safe as far as known", "11.0.1"]),
            ("update needed", "11.0.1", (_, _) => Task.FromResult(updateJson), false, 0, true, ["Update needed", "11.0.3", "2026-12-20", "CVE-2026-99002", "CVE-2026-99003", "agniweb build", "copy the files"]),
            ("cached 3 days ago", "11.0.1", static (_, _) => throw new HttpRequestException("offline"), true, 3, true, ["safe as far as known", "last checked 3 days ago", "could not be read"]),
            ("unknown offline", "11.0.1", static (_, _) => throw new HttpRequestException("offline"), false, 0, false, ["not known", "could not be read", "Run agniwatch dotnet again"]),
            ("unknown damaged", "11.0.1", static (_, _) => Task.FromResult("{"), false, 0, false, ["not known", "damaged"]),
        ];

        foreach ((string name, string version, Func<Uri, CancellationToken, Task<string>> fetch, bool cacheFirst, int daysLater, bool expectedFound, string[] parts) in rows)
        {
            using Place place = new();
            StepClock clock = new(Now);
            WriteLive(place.Folder, version, clock.GetUtcNow());
            if (cacheFirst)
            {
                await new DotnetCheck(place.Folder, clock, (_, _) => Task.FromResult(safeJson)).CheckAsync(version, cancellationToken);
                clock.Advance(TimeSpan.FromDays(daysLater));
                WriteLive(place.Folder, version, clock.GetUtcNow());
            }

            LogReader reader = new(place.Folder, "0.2.0", clock, worldTime: false);
            LogAnswer answer = await reader.DotnetAsync(fetch, cancellationToken);
            Check.Equal(expectedFound, answer.Found, name);
            string text = answer.ToText();
            foreach (string part in parts)
            {
                Check.True(text.Contains(part, StringComparison.Ordinal), $"{name}: expected '{part}' in '{text}'");
            }

            string json = answer.ToJson();
            using JsonDocument parsed = JsonDocument.Parse(json);
            Check.Equal(expectedFound, parsed.RootElement.GetProperty("found").GetBoolean(), name);
        }

        using Place missingLog = new();
        string missingFolder = Path.Combine(missingLog.Folder, "missing");
        using StringWriter output = new();
        using StringWriter errors = new();
        int missingCode = await AgniWatch.Tool.Program.RunAsync(["dotnet", "--log", missingFolder], output, errors, TimeProvider.System, cancellationToken);
        Check.Equal(2, missingCode);
        Check.Contains("no security log", errors.ToString());

        using Place emptyLog = new();
        int emptyCode = await AgniWatch.Tool.Program.RunAsync(["dotnet", "--log", emptyLog.Folder], output, errors, TimeProvider.System, cancellationToken);
        Check.Equal(1, emptyCode);
        Check.Contains("version of the website is not known", output.ToString());
    }

    [Test]
    private static async Task Build_warns_when_packed_dotnet_has_problems_and_still_succeeds(CancellationToken cancellationToken)
    {
        await ReviewRowsAsync(cancellationToken);
        string updateJson = ReleasesJson("11.0.2",
            ("11.0.2", "2026-12-10", true, ["CVE-2026-99004"]),
            ("11.0.1", "2026-11-10", false, []));
        string safeJson = ReleasesJson("11.0.2", ("11.0.2", "2026-12-20", false, []));

        (string Name, string Runtime, string Inside, Func<Uri, CancellationToken, Task<string>> Fetch, string[] Expected, bool Empty)[] rows =
        [
            ("update needed", "11.0.1", "11.0.1", (_, _) => Task.FromResult(updateJson), ["WARNING:", "11.0.1", "CVE-2026-99004", "11.0.2", "2026-12-10", "agniweb build", "copy the files"], false),
            ("different inside version vulnerable", "11.0.2", "11.0.1", (_, _) => Task.FromResult(updateJson), ["11.0.1", "CVE-2026-99004"], false),
            ("safe", "11.0.2", "11.0.2", (_, _) => Task.FromResult(safeJson), [], true),
            ("offline succeeds quietly", "11.0.1", "11.0.1", static (_, _) => throw new HttpRequestException("offline"), [], true),
            ("damaged list succeeds quietly", "11.0.1", "11.0.1", static (_, _) => Task.FromResult("{"), [], true),
        ];

        foreach ((string name, string runtime, string inside, Func<Uri, CancellationToken, Task<string>> fetch, string[] expected, bool empty) in rows)
        {
            using StringWriter output = new();
            DotnetCheck check = new(null, new StepClock(Now), fetch);
            await DotnetWarning.WriteAsync(runtime, inside, output, check, cancellationToken);
            string written = output.ToString();
            if (empty)
            {
                Check.Equal("", written, name);
            }
            else
            {
                foreach (string part in expected)
                {
                    Check.True(written.Contains(part, StringComparison.Ordinal), $"{name}: expected '{part}' in '{written}'");
                }
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            using Place buildPlace = new();
            string project = Directory.CreateDirectory(Path.Combine(buildPlace.Folder, "project")).FullName;
            await File.WriteAllTextAsync(Path.Combine(project, "main.agni"), "", cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(project, "agni.toml"), "", cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(project, "agni.lock"), $"# text\nAgni.Web.Wire {LibraryVersion.Text} sha512-{Convert.ToBase64String(new byte[64])}\n", cancellationToken);
            string agni = Path.Combine(buildPlace.Folder, "agni");
            string warning = $"the package Agni.Web.Wire {LibraryVersion.Text} has a known security problem (moderate).";
            string response = JsonSerializer.Serialize(new
            {
                files = new { program = "bin/main", beside = Array.Empty<string>() },
                securityWarnings = new[] { warning },
            });
            await File.WriteAllTextAsync(agni, "#!/bin/sh\n[ \"$1\" = check ] && exit 0\nmkdir -p bin\necho new > bin/main\necho '" + response + "'\n", cancellationToken);
            File.SetUnixFileMode(agni, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string front = Path.Combine(buildPlace.Folder, "front");
            await File.WriteAllTextAsync(front, "new", cancellationToken);
            BuiltProgram built = await Website.BuildAsync(Path.Combine(project, "main.agni"), new AgniCommand(agni, buildPlace.Folder), _ => Task.FromResult(front), cancellationToken);
            Check.True(File.Exists(Path.Combine(project, built.File)), "built file exists without network");
            Check.Equal("Agni.Web.Wire", built.Packages.Single().Name);
            Check.Equal(LibraryVersion.Text, built.Packages.Single().Version);
            Check.Contains("moderate severity", built.Warnings.Single());
            Check.Equal(0, built.Reviews.Count);
            Check.Equal(2, built.Files.Count);
            using var records = AgniWeb.PrivateFolder.Create("agni-operator-");
            string review = Path.Combine(records.Place, "operator.json");
            PackagePart part = built.Packages.Single();
            string key = part.Name + "/" + part.Version;
            string restore = Directory.CreateDirectory(Path.Combine(project, ".agni", "restore", "obj")).FullName;
            var assets = new
            {
                version = 4,
                targets = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["net11.0"] = new Dictionary<string, object>(StringComparer.Ordinal) { [key] = new { type = "package" } },
                },
                libraries = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    [key] = new { type = "package", sha512 = part.Content[7..], files = new[] { "lib/net11.0/wire.dll" } },
                },
            };
            await File.WriteAllTextAsync(Path.Combine(restore, "project.assets.json"), JsonSerializer.Serialize(assets), cancellationToken);
            var approved = Approved(part) with { PublishedAt = "2020-01-01T00:00:00Z", ApprovedAt = "2020-01-10T00:00:00Z" };
            await WriteReviewAsync(review, Records(approved), cancellationToken);
            BuiltProgram reviewed = await Website.BuildAsync(Path.Combine(project, "main.agni"), new AgniCommand(agni, buildPlace.Folder),
                _ => Task.FromResult(front), review, cancellationToken);
            Check.Equal(approved, reviewed.Reviews.Single());
            Check.Contains("moderate severity", reviewed.Warnings.Single());
            async Task<string> ChangedReviewAsync(CancellationToken stop)
            {
                await WriteReviewAsync(review, Records(approved with { Reviewer = "another" }), stop);
                return front;
            }

            try
            {
                await Website.BuildAsync(Path.Combine(project, "main.agni"), new AgniCommand(agni, buildPlace.Folder),
                    ChangedReviewAsync, review, cancellationToken);
                Check.True(false, "a changed package review must stop the build");
            }
            catch (NotBuiltException refused)
            {
                Check.Contains("review changed", refused.Message);
            }
        }
    }

    [Test]
    private static async Task New_log_events_are_recorded_and_explained(CancellationToken cancellationToken)
    {
        EventKind[] added = [Events.DotnetSafe, Events.DotnetUpdateNeeded, Events.DotnetNotKnown];
        foreach (EventKind kind in added)
        {
            Check.True(kind.Number is >= 1020 and <= 1024, $"event {kind.Number} in range");
            Check.True(Events.All.Contains(kind), $"event {kind.Number} registered");
            (string often, string todo) = Explain.Of(kind);
            Check.True(often.Length > 0 && todo.Length > 0 && !often.Contains("newer version", StringComparison.Ordinal), $"event {kind.Number} explained");
        }

        using Place place = new();
        StepClock clock = new(Now);
        await using (FileEventLog log = new(place.Folder, "0.2.0", clock))
        {
            log.Write(new Happening(Events.Started) { Detail = "Agni.Web 0.2.0, .NET 11.0.1" });
            log.Write(new Happening(Events.DotnetSafe) { Detail = ".NET 11.0.1" });
            log.Write(new Happening(Events.DotnetUpdateNeeded) { Detail = ".NET 11.0.1 -> 11.0.2 (CVE-2026-99001)" });
            log.Write(new Happening(Events.DotnetNotKnown) { Detail = "no network" });
        }

        LogReader reader = new(place.Folder, "0.2.0", clock, worldTime: false);
        LogAnswer month = await reader.MonthAsync(new DateOnly(2026, 12, 1), cancellationToken);
        Check.True(month.Found, "monthly report found");
        Check.Contains("known security problems", month.ToText());
        Check.Contains("agniweb build", month.ToText());

        LogAnswer check = await reader.CheckAsync(cancellationToken);
        Check.True(check.Complete, "log is complete");
    }

    private static void WriteLive(string logFolder, string dotnet, DateTimeOffset time)
    {
        LiveState state = new(time, time, "0.2.0", false, true, new LiveTarget(100, 99),
            LiveCount.None, LiveCount.None, LiveCount.None, [], [], [], dotnet);
        Check.True(new LiveFolder(logFolder).Write(state), "live state written");
    }

    private static HttpResponseMessage Redirect(string to)
    {
        HttpResponseMessage response = new(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to, UriKind.RelativeOrAbsolute);
        return response;
    }

    private static async Task<string> RefusalAsync(Func<Task<string>> action)
    {
        try
        {
            await action();
            return "";
        }
        catch (IOException error)
        {
            return error.Message;
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class StepClock(DateTimeOffset start) : TimeProvider
    {
        private readonly Lock gate = new();
        private DateTimeOffset now = start;
        private readonly List<(TimerCallback Callback, object? State, DateTimeOffset FireAt)> timers = [];

        public override DateTimeOffset GetUtcNow()
        {
            lock (gate)
            {
                return now;
            }
        }

        public void Advance(TimeSpan by)
        {
            List<(TimerCallback Callback, object? State)> due = [];
            lock (gate)
            {
                now += by;
                for (int i = timers.Count - 1; i >= 0; i--)
                {
                    if (timers[i].FireAt <= now)
                    {
                        due.Add((timers[i].Callback, timers[i].State));
                        timers.RemoveAt(i);
                    }
                }
            }

            foreach ((TimerCallback callback, object? state) in due)
            {
                callback(state);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (gate)
            {
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    timers.Add((callback, state, now + dueTime));
                }
            }

            return new NoopTimer();
        }

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = PrivateTestFolder.Create("agni-dotnet-");

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
