using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgniWatch;
using AgniWatch.Addresses;
using AgniWatch.Live;
using AgniWatch.Reader;
using AgniWatch.Switches;

namespace AgniWeb.Tool;

internal static class Attack
{
    private const int MostTries = 2500;
    private const int MostWaits = 6;
    private const int LongestKeyFile = 64 * 1024;
    private const int LongestText = 10_000;
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(15);

    private const string SearchLimited = "Not tested: the limit of requests a minute was reached while a fitting key was searched. " + TooMany;
    private const string TooMany = "Give this website more with requests_per_minute_network and requests_per_minute_person, or wait a minute.";

    private static readonly int[] Strangers = [401, 403];
    private static readonly int[] WrongData = [400, 415, 422];
    private static readonly int[] TooLarge = [413];

    private sealed record Try(string Name, string Method, string Path, string? Body, string? Key, int[] Right);
    private sealed record Result(string Name, bool Passed, string Reason);

    public static async Task<int> RunAsync(string folder, string? keyFile, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync("This checks the website running from this folder. It may be slow for a few minutes. It opens addresses, and sends data that must be refused. If a protection is missing, test data may be saved. Type yes to start.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        if (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) != "yes")
        {
            await output.WriteLineAsync("No test was run. Type yes next time if you want to run it.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        try
        {
            return await CheckAsync(Path.GetFullPath(folder), keyFile, output, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is HttpRequestException || problem is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            await output.WriteLineAsync("The test ended early: the website stopped answering.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            await output.WriteLineAsync($"The test ended early: {problem.Message}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task<int> CheckAsync(string folder, string? keyFile, TextWriter output, CancellationToken cancellationToken)
    {
        (string? place, string unknown) = LogPlace.Find(folder);
        if (place is null)
        {
            await output.WriteLineAsync(("The test did not start. " + unknown).AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        string logs = Path.Combine(folder, place);
        LogFile.CheckReadable(logs);
        (AddressList? list, string wrong) = await AddressFiles.ReadAsync(logs, null, cancellationToken).ConfigureAwait(false);
        LiveFolder signs = new(logs);
        LiveState? state = signs.ReadState();
        if (list is null || state is null)
        {
            await output.WriteLineAsync(($"The test did not start. {(list is null ? wrong : "Start the website from this folder first. " + signs.Problem)}").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        TimeSpan age = DateTimeOffset.UtcNow - state.Time;
        StringComparison paths = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(list.Folder)), Path.TrimEndingDirectorySeparator(folder), paths)
            || state.Stopped || age < -LongestSilence || age > LongestSilence)
        {
            await output.WriteLineAsync("The test did not start. No running website can be seen in this folder. Start it and try again.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        int port = list.Port;
        ListedAddress[] routes = list.Addresses;
        if (await SwitchOnAsync(folder, place, cancellationToken).ConfigureAwait(false) is { } switched)
        {
            await output.WriteLineAsync(switched.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        Dictionary<string, string> keys = new(StringComparer.Ordinal);
        if (keyFile is not null && await ReadKeysAsync(Path.GetFullPath(keyFile, folder), keys, cancellationToken).ConfigureAwait(false) is { } badKeys)
        {
            await output.WriteLineAsync(badKeys.AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        string reportFolder = Path.Combine(logs, "attack");
        LogFile.MakeFolder(reportFolder);
        await using FileEventLog events = new(reportFolder, "attack");
        if (!events.CanWrite)
        {
            throw new IOException("The attack report cannot be written.");
        }

        events.Write(new Happening(Events.AttackStarted));
        DateTimeOffset since = DateTimeOffset.UtcNow.AddSeconds(-1);
        using SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false, UseProxy = false, MaxConnectionsPerServer = 57,
            ConnectCallback = static async (context, token) =>
            {
                Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        using HttpClient client = new(handler) { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(5) };
        if (!await IsOurWebsiteAsync(client, port, logs, since, cancellationToken).ConfigureAwait(false))
        {
            await output.WriteLineAsync($"The test did not start. The program on port {port} does not write into this website's log, or this website is too busy to tell. Stop other programs that use it, make sure that it was started from this folder, and try again.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        List<Try> tries = [];
        List<Result> results = [];
        foreach (ListedAddress route in routes)
        {
            if (route.Access != ListedAddress.Everybody)
            {
                tries.Add(new Try($"stranger without a key: {route.Method} {route.Path}", route.Method, route.Path, null, null, Strangers));
                tries.Add(new Try($"stranger with a wrong key: {route.Method} {route.Path}", route.Method, route.Path, null, "agni-attack-wrong-key-" + Guid.NewGuid().ToString("N"), Strangers));
            }

            if (route.Takes.Count > 0)
            {
                string? key = null;
                if (route.Access != ListedAddress.Everybody)
                {
                    (key, Result told) = await KeyForAsync(client, route, keys, port, cancellationToken).ConfigureAwait(false);
                    results.Add(told);
                }

                if (route.Access == ListedAddress.Everybody || key is not null)
                {
                    results.AddRange(AddData(tries, route, key));
                    if (route.MostBytes > 1_048_576)
                    {
                        results.Add(new Result($"size limit: {route.Method} {route.Path}", true,
                            "Not tested: this address allows more than the self-test's one megabyte cap."));
                    }
                }
            }
        }

        tries = [.. tries.OrderBy(static one => one.Right != Strangers ? 2 : one.Key is null ? 0 : 1)];
        int cut = Math.Max(0, tries.Count - MostTries);
        if (cut > 0)
        {
            results.Add(new Result("further tries", true, $"Not tested: this website needs {tries.Count} tries, and one run makes at most {MostTries}. {cut} were left out."));
            tries.RemoveRange(MostTries, cut);
        }

        List<(string Number, string Address)> numbers = [];
        List<string> wrongKeys = [.. tries.Where(static one => one.Key?.StartsWith("agni-attack-wrong-key-", StringComparison.Ordinal) == true).Select(static one => one.Key!)];
        foreach (Try attempt in tries)
        {
            try
            {
                using HttpResponseMessage answer = await SendAsync(client, attempt, port, cancellationToken).ConfigureAwait(false);
                string body = await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                int status = (int)answer.StatusCode;
                bool refused = attempt.Right.Contains(status);
                bool clean = Clean(body, status, answer.Headers.TryGetValues("X-Request-Number", out IEnumerable<string>? requestNumbers) ? requestNumbers.FirstOrDefault() : null);
                results.Add(new Result(attempt.Name, status == 429 || refused && clean, !refused ? status == 429 ? "Not tested: the limit of requests a minute was reached. " + TooMany : status < 400 ? $"It was ACCEPTED (answer {status}). The protection is missing: tell the developer." : attempt.Right == Strangers ? $"It was not stopped at the door (answer {status})." : $"It was refused in an unexpected way (answer {status})." :
                    !clean ? "The answer showed inside details. Repeat this address and inspect its answer." : "Refused cleanly."));
                if (refused && answer.Headers.TryGetValues("X-Request-Number", out IEnumerable<string>? values))
                {
                    string address = attempt.Key?.StartsWith("agni-attack-wrong-key-", StringComparison.Ordinal) == true ? "" : attempt.Method + " " + attempt.Path;
                    numbers.AddRange(values.Select(value => (value, address)));
                }
                else if (refused)
                {
                    results.Add(new Result(attempt.Name + " log", false, "No request number was returned. Check the security log."));
                }
            }
            catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or UriFormatException)
            {
                results.Add(new Result(attempt.Name, false, "The website did not answer. Repeat this address."));
            }
        }

        string healthy = routes.FirstOrDefault(static route => route.Method == "GET" && route.Access == "everybody")?.Path ?? "/health";
        using (CancellationTokenSource load = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            load.CancelAfter(TimeSpan.FromSeconds(20));
            Socket[] slow = [new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp),
                new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp),
                new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)];
            try
            {
                foreach (Socket socket in slow)
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, load.Token).ConfigureAwait(false);
                    await socket.SendAsync("GET /health HTTP/1.1\r\nHost: localhost\r\nX-Slow: "u8.ToArray().AsMemory(), SocketFlags.None, load.Token).ConfigureAwait(false);
                }
            }
            catch (Exception problem) when (problem is SocketException or OperationCanceledException)
            {
                results.Add(new Result("slow visitors", false, "A slow connection could not be opened. Repeat with three slow visitors."));
            }

            Task[] crowd = [.. Enumerable.Range(0, 12).Select(async _ =>
            {
                using HttpResponseMessage answer = await client.GetAsync(healthy, load.Token).ConfigureAwait(false);
            })];
            try
            {
                await Task.WhenAll(crowd).ConfigureAwait(false);
                using HttpResponseMessage answer = await SendAsync(client, new Try("an honest visitor", "GET", "/health", null, null, [200]), port, cancellationToken).ConfigureAwait(false);
                results.Add(new Result("many visitors", answer.IsSuccessStatusCode, answer.IsSuccessStatusCode ? "An honest visitor was still answered." : $"An honest visitor was not answered while others were busy (answer {(int)answer.StatusCode})."));
            }
            catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException)
            {
                results.Add(new Result("many visitors", false, "An honest visitor did not get an answer. Repeat with twelve visitors."));
            }

            foreach (Socket socket in slow)
            {
                socket.Dispose();
            }
        }

        await Task.Delay(TimeSpan.FromSeconds(11), cancellationToken).ConfigureAwait(false);
        string[] secrets = [.. wrongKeys, .. keys.Values];
        (KitQuestion seen, LogState log) = await LogReading.ReadAsync(logs, () => new KitQuestion(since, numbers.Select(static one => one.Number), secrets), new Wording(TimeZoneInfo.Utc, true), DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        string[] missing = [.. numbers.Where(one => !seen.Found.Contains(one.Number) && !seen.Groups.Contains(one.Address)).Select(static one => one.Number)];
        results.Add(missing.Length == 0 && log.Damage.Count == 0
            ? new Result("security log", true, numbers.Count == 0 ? "Not tested: no request was refused." : $"All {numbers.Count} refused requests are in it.")
            : new Result("security log", false, log.Damage.Count > 0 ? "It is damaged. Run agniwatch check." : $"{missing.Length} refused requests are missing in it, for example {missing[0]}."));
        results.Add(seen.Leaked
            ? new Result("keys in the log", false, "A key stands in the security log. Do not share this log, and tell the developer.")
            : new Result("keys in the log", true, secrets.Length == 0 ? "Not tested: no key was used in this test." : log.Whole ? "No key stands in the security log." : "Not tested: the security log is damaged or has gaps, so not everything in it could be searched. Run agniwatch check."));

        int failed = results.Count(static result => !result.Passed);
        StringBuilder report = new();
        report.AppendLine("WEB-1200: the owner started this security self-test.");
        int open = results.Count(static result => result.Reason.StartsWith("Not tested", StringComparison.Ordinal)) + Math.Max(0, cut - 1);
        report.AppendLine(failed == 0 ? open == 0 ? "Passed: no problem was found." : $"No problem was found, but {open} check(s) could NOT be made. See below." : $"Failed: {failed} check(s) found a problem.");
        foreach (Result result in results)
        {
            report.AppendLine((result.Reason.StartsWith("Not tested", StringComparison.Ordinal) ? "Not tested" : result.Passed ? "Passed" : "Failed") + ": " + result.Name + ". " + result.Reason.Replace("Not tested: ", "", StringComparison.Ordinal));
        }

        report.AppendLine(open == 0 ? "Every planned check was made." : $"{open} check(s) could NOT be made. They are listed above as not tested.");
        string pathReport = Path.Combine(reportFolder, "report-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + ".txt");
        await using (FileStream file = LogFile.CreatePrivate(pathReport, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None }))
        await using (StreamWriter writer = new(file))
        {
            await writer.WriteAsync(report.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await output.WriteLineAsync(report.ToString().AsMemory(), CancellationToken.None).ConfigureAwait(false);
        await output.WriteLineAsync(("Private report: " + pathReport).AsMemory(), CancellationToken.None).ConfigureAwait(false);
        return failed == 0 ? 0 : 1;
    }

    private static bool Clean(string body, int status, string? number)
    {
        if (body.Contains("System.", StringComparison.OrdinalIgnoreCase) || body.Contains(" at ", StringComparison.OrdinalIgnoreCase) ||
            body.Contains("Exception", StringComparison.OrdinalIgnoreCase) || body.Contains("StackTrace", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (number is null)
        {
            return body.Length < 1024;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && root.EnumerateObject().Count() == 3 &&
                root.GetProperty("status").GetInt32() == status &&
                root.GetProperty("request").GetString() == number &&
                root.GetProperty("title").GetString() is { Length: < 500 };
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Try attempt, int port, CancellationToken cancellationToken)
    {
        for (int round = 0; ; round++)
        {
            using HttpRequestMessage request = new(new HttpMethod(attempt.Method), attempt.Path);
            request.Headers.Add("Origin", $"http://127.0.0.1:{port}");
            if (attempt.Key is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", attempt.Key);
            }

            if (attempt.Body is not null)
            {
                request.Content = new StringContent(attempt.Body, Encoding.UTF8, "application/json");
            }

            HttpResponseMessage answer = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (answer.StatusCode != HttpStatusCode.TooManyRequests || round == MostWaits)
            {
                return answer;
            }

            TimeSpan wait = answer.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1);
            answer.Dispose();
            await Task.Delay(wait < LongestPause ? wait : LongestPause, cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<Result> AddData(List<Try> tries, ListedAddress route, string? key)
    {
        string name = route.Method + " " + route.Path;
        if (route.Takes.FirstOrDefault(static field => field.Kind == ListedField.TextKind && field.Least > LongestText) is { } far)
        {
            return [new Result("wrong data: " + name, true, $"Not tested: {far.Name} needs a longer text than this self-test sends ({LongestText} letters).")];
        }

        ListedField first = route.Takes[0];
        string right = Body(route, first, Valid(first));
        string value = JsonSerializer.Serialize(first.Name) + ":" + Valid(first);
        List<(string Label, string? Body)> rows =
        [
            ("missing", "{}"), ("unknown", right[..^1] + ",\"agni_unknown_field\":true}"), ("doubled", right[..^1] + "," + value + "}"),
            ("broken JSON", right[..^1]), ("too deep", right[..^1] + ",\"agni_unknown_field\":" + new string('[', 40) + "0" + new string(']', 40) + "}"),
        ];
        foreach (ListedField field in route.Takes)
        {
            rows.Add(($"wrong kind in {field.Name}", Body(route, field, field.Kind == ListedField.TextKind ? "7" : "\"seven\"")));
            if (field.Kind == ListedField.TextKind && field.Least > 0)
            {
                rows.Add(($"too short {field.Name}", Body(route, field, Text(field.Least - 1))));
            }

            if (field.Kind == ListedField.TextKind)
            {
                rows.Add(($"too long {field.Name}", field.Most < LongestText ? Body(route, field, Text(field.Most + 1)) : null));
            }

            if (field.Kind == ListedField.NumberKind && field.Least > long.MinValue)
            {
                rows.Add(($"too small {field.Name}", Body(route, field, Number(field.Least - 1))));
            }

            if (field.Kind == ListedField.NumberKind && field.Most < long.MaxValue)
            {
                rows.Add(($"too large {field.Name}", Body(route, field, Number(field.Most + 1))));
            }
        }

        List<Result> leftOut = [];
        foreach ((string label, string? body) in rows)
        {
            if (body is not null && Encoding.UTF8.GetByteCount(body) <= route.MostBytes)
            {
                tries.Add(new Try(label + ": " + name, route.Method, route.Path, body, key, WrongData));
            }
            else
            {
                leftOut.Add(new Result(label + ": " + name, true, body is null ? $"Not tested: it needs a longer text than this self-test sends ({LongestText} letters)." : "Not tested: this data would be larger than the address accepts."));
            }
        }

        if (route.MostBytes <= 1_048_576)
        {
            tries.Add(new Try("too many bytes: " + name, route.Method, route.Path, right + new string(' ', route.MostBytes), key, TooLarge));
        }

        return leftOut;
    }

    private static string Body(ListedAddress route, ListedField changed, string value) =>
        "{" + string.Join(",", route.Takes.Select(field => JsonSerializer.Serialize(field.Name) + ":" + (field == changed ? value : Valid(field)))) + "}";

    private static string Valid(ListedField field) => field.Kind switch
    {
        ListedField.TextKind => Text(Math.Min(field.Least, LongestText)),
        ListedField.NumberKind => Number(field.Least),
        _ => "true",
    };

    private static string Text(long length) => "\"" + new string('x', (int)length) + "\"";

    private static string Number(long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<string?> SwitchOnAsync(string folder, string place, CancellationToken cancellationToken)
    {
        try
        {
            SwitchEntry[] on = [.. SwitchEntry.Latest(await new SwitchFile(folder, place).ReadAsync(cancellationToken).ConfigureAwait(false)).Where(static one => one.On)];
            return on.Length == 0 ? null
                : $"The test did not start, because an emergency switch is set ({on[0].Setting}). It would refuse the test for another reason. Test when the switches are off.";
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "The test did not start. " + problem.Message;
        }
    }

    private static async Task<string?> ReadKeysAsync(string path, Dictionary<string, string> keys, CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream file = LogFile.OpenRead(path);
            if (file.Length > LongestKeyFile)
            {
                return "The test did not start. The key file is too large.";
            }

            using JsonDocument document = await JsonDocument.ParseAsync(file, cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (JsonProperty item in document.RootElement.EnumerateObject())
            {
                string key = item.Value.GetString() ?? "";
                if (key.Length is < 1 or > 500 || !key.All(char.IsAsciiLetterOrDigit) || !keys.TryAdd(item.Name, key))
                {
                    return "The test did not start. The key file has a wrong or doubled key. Copy the keys from the screen of the website, for example {\"ann\": \"KEY\"}.";
                }
            }

            return keys.Count == 0 ? "The test did not start. The key file has no keys." : null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return $"The test did not start. The key file cannot be used. {problem.Message}";
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            return "The test did not start. The key file must look like this: {\"ann\": \"KEY\"}.";
        }
    }

    private static async Task<bool> IsOurWebsiteAsync(HttpClient client, int port, string logs, DateTimeOffset since, CancellationToken cancellationToken)
    {
        string unknown = "/agni-self-test-" + Guid.NewGuid().ToString("N");
        Try[] questions = [new("", "GET", unknown, null, null, []), new("", "OPTIONS", unknown, null, null, []), new("", "HEAD", "/health", null, null, [])];
        for (int round = 0; round < 2 * questions.Length; round++)
        {
            try
            {
                using HttpResponseMessage answer = await SendAsync(client, questions[round % questions.Length], port, cancellationToken).ConfigureAwait(false);
                string number = answer.Headers.TryGetValues("X-Request-Number", out IEnumerable<string>? values) ? values.First() : "";
                for (int look = 0; number.Length > 0 && look < 8; look++)
                {
                    (KitQuestion seen, _) = await LogReading.ReadAsync(logs, () => new KitQuestion(since, [number], []), new Wording(TimeZoneInfo.Utc, true), DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
                    if (seen.Found.Count == 1)
                    {
                        return true;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        return false;
    }

    private static async Task<(string? Key, Result Told)> KeyForAsync(HttpClient client, ListedAddress route, Dictionary<string, string> keys, int port, CancellationToken cancellationToken)
    {
        string name = $"signed-in data: {route.Method} {route.Path}";
        bool known = false, limited = false;
        string? fits = null;
        foreach (string key in keys.Values)
        {
            using HttpResponseMessage answer = await SendAsync(client, new Try("", route.Method, route.Path, "{", key, []), port, cancellationToken).ConfigureAwait(false);
            known |= answer.StatusCode == HttpStatusCode.Forbidden;
            limited |= answer.StatusCode == HttpStatusCode.TooManyRequests;
            fits ??= answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests ? null : key;
        }

        if (fits is not null)
        {
            return (fits, route.Access == ListedAddress.SignedIn ? new Result(name, true, "A key of the key file fits.")
                : known ? new Result($"a person without the role {route.Access}: {route.Method} {route.Path}", true, "Refused cleanly.")
                : limited ? new Result($"a person without the role {route.Access}: {route.Method} {route.Path}", true, SearchLimited)
                : new Result($"a person without the role {route.Access}: {route.Method} {route.Path}", true, "Not tested: every person of the key file may use it. Add one who may not."));
        }

        return (null, new Result(name, true, keys.Count == 0 ? "Not tested: no key file was given. Run again with --key-file."
            : limited ? SearchLimited
            : known ? "Not tested: nobody in the key file has the needed role."
            : "Not tested: the keys of the key file are not valid. The website makes new keys at every start; copy them again."));
    }
}

internal sealed class KitQuestion(DateTimeOffset since, IEnumerable<string> numbers, string[] secrets) : ILogQuestion
{
    private readonly HashSet<string> wanted = [.. numbers];

    public HashSet<string> Found { get; } = [];

    public HashSet<string> Groups { get; } = [];

    public bool Leaked { get; private set; }

    public void Take(LogRecord record)
    {
        if (!record.IsSince(since))
        {
            return;
        }

        if (wanted.Contains(record.Request))
        {
            Found.Add(record.Request);
        }

        if (record.IsGroup)
        {
            Groups.Add(record.Address);
        }

        Leaked |= secrets.Any(secret => new[] { record.Address, record.Detail, record.Who, record.From, record.Request }.Any(text => text.Contains(secret, StringComparison.OrdinalIgnoreCase)));
    }

    public LogAnswer Tell(LogState state) => new("", false, [], []);
}
