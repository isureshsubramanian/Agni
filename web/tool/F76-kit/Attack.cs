using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgniWatch;
using AgniWatch.Addresses;
using AgniWatch.Live;

namespace AgniWeb.Tool;

internal static class Attack
{
    private const int MostTries = 1000;
    private const int LongestText = 10_000;
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestSilence = TimeSpan.FromSeconds(15);

    private static readonly int[] Strangers = [401, 403];
    private static readonly int[] WrongData = [400, 415, 422];
    private static readonly int[] TooLarge = [413];

    private sealed record Try(string Name, string Method, string Path, string? Body, string? Key, int[] Right);
    private sealed record Result(string Name, bool Passed, string Reason);

    public static async Task<int> RunAsync(string folder, string? keyFile, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync("This checks the website running from this folder. It may be slow for a minute. Only data that must be refused is sent; if a protection is missing, test data may be saved. Type yes to start.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        if (await input.ReadLineAsync(cancellationToken).ConfigureAwait(false) != "yes")
        {
            await output.WriteLineAsync("No test was run. Type yes next time if you want to run it.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        try
        {
            return await CheckAsync(Path.GetFullPath(folder), keyFile, output, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            await output.WriteLineAsync("The test could not start. Check the private live files and try again.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }
    }

    private static async Task<int> CheckAsync(string folder, string? keyFile, TextWriter output, CancellationToken cancellationToken)
    {
        string logs = Path.Combine(folder, "logs");
        string live = Path.Combine(logs, "live");
        LogFile.CheckReadable(logs);
        LogFile.CheckReadable(live);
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
            await output.WriteLineAsync("The test did not start. No website is running from this folder. Start it and try again.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return 2;
        }

        int port = list.Port;
        ListedAddress[] routes = list.Addresses;
        Dictionary<string, string> keys = new(StringComparer.Ordinal);
        if (keyFile is not null)
        {
            string path = Path.GetFullPath(keyFile);
            LogFile.CheckReadable(Path.GetDirectoryName(path) ?? "");
            using JsonDocument document = await ReadAsync(path, cancellationToken).ConfigureAwait(false);
            foreach (JsonProperty item in document.RootElement.EnumerateObject())
            {
                string key = item.Value.GetString() ?? "";
                if (key.Length is < 1 or > 500 || keys.ContainsKey(item.Name))
                {
                    throw new InvalidOperationException("The key file is not valid.");
                }

                keys.Add(item.Name, key);
            }
        }

        string reportFolder = Path.Combine(logs, "attack");
        LogFile.MakeFolder(reportFolder);
        await using FileEventLog events = new(reportFolder, "attack");
        if (!events.CanWrite)
        {
            throw new IOException("The attack report cannot be written.");
        }

        events.Write(new Happening(Events.AttackStarted));
        string security = Path.Combine(logs, "security.log");
        long logStart;
        using (FileStream file = LogFile.OpenRead(security))
        {
            logStart = file.Length;
        }

        List<Try> tries = [];
        List<Result> results = [];
        foreach (ListedAddress route in routes)
        {
            if (route.Access != "everybody")
            {
                tries.Add(new Try($"stranger without a key: {route.Method} {route.Path}", route.Method, route.Path, null, null, Strangers));
                tries.Add(new Try($"stranger with a wrong key: {route.Method} {route.Path}", route.Method, route.Path, null, "agni-attack-wrong-key-" + Guid.NewGuid().ToString("N"), Strangers));
            }

            if (route.Takes.Count > 0)
            {
                string? key = route.Access == "everybody" ? null : keys.Values.FirstOrDefault();
                if (route.Access == "everybody" || key is not null)
                {
                    AddData(tries, route, key);
                    if (route.MostBytes > 1_048_576)
                    {
                        results.Add(new Result($"size limit: {route.Method} {route.Path}", true,
                            "Not tested: this address allows more than the self-test's one megabyte cap."));
                    }
                }
            }
        }

        if (tries.Count > MostTries)
        {
            results.Add(new Result("further tries", true, $"Not tested: this website has more tries than the {MostTries} of one run."));
            tries.RemoveRange(MostTries, tries.Count - MostTries);
        }

        List<(string Number, string Address)> numbers = [];
        List<string> wrongKeys = [.. tries.Where(static one => one.Key?.StartsWith("agni-attack-wrong-key-", StringComparison.Ordinal) == true).Select(static one => one.Key!)];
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
        foreach (Try attempt in tries)
        {
            try
            {
                using HttpResponseMessage answer = await SendAsync(client, attempt, port, cancellationToken).ConfigureAwait(false);
                string body = await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                int status = (int)answer.StatusCode;
                bool refused = attempt.Right.Contains(status);
                bool clean = Clean(body, status, answer.Headers.TryGetValues("X-Request-Number", out IEnumerable<string>? requestNumbers) ? requestNumbers.FirstOrDefault() : null);
                results.Add(new Result(attempt.Name, refused && clean, !refused ? $"The answer was {status}. Repeat this address and check its refusal." :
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
                using HttpResponseMessage answer = await client.GetAsync("/health", load.Token).ConfigureAwait(false);
                results.Add(new Result("many visitors", answer.IsSuccessStatusCode, answer.IsSuccessStatusCode ? "An honest visitor was answered." : "An honest visitor was refused. Repeat with twelve visitors."));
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
        string log;
        try
        {
            log = await ReadTextAsync(security, logStart, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            log = "";
            results.Add(new Result("security log", false, "The log moved or could not be read. Check the private security log."));
        }
        foreach ((string number, string address) in numbers)
        {
            if (!log.Contains("\"request\":\"" + number + "\"", StringComparison.Ordinal) &&
                !log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Any(line =>
                    line.Contains("\"times\":", StringComparison.Ordinal) &&
                    line.Contains("\"address\":" + JsonSerializer.Serialize(address), StringComparison.Ordinal)))
            {
                results.Add(new Result("security log", false, "A refused request number was missing. Check security.log."));
            }
        }

        if (wrongKeys.Any(key => log.Contains(key, StringComparison.Ordinal)))
        {
            results.Add(new Result("wrong keys in log", false, "A wrong key appeared in the log. Stop sharing this log and fix the leak."));
        }

        if (routes.Any(static route => route.Takes.Count > 0 && route.Access != "everybody") && keys.Count == 0)
        {
            results.Add(new Result("signed-in data checks", true, "Not tested: no key file was given. Run again with --key-file."));
        }

        int failed = results.Count(static result => !result.Passed);
        StringBuilder report = new();
        report.AppendLine("WEB-1200: the owner started this security self-test.");
        report.AppendLine(failed == 0 ? "Passed: the checks that ran found no problem." : $"Failed: {failed} check(s) found a problem.");
        foreach (Result result in results)
        {
            report.AppendLine((result.Reason.StartsWith("Not tested", StringComparison.Ordinal) ? "Not tested" : result.Passed ? "Passed" : "Failed") + ": " + result.Name + ". " + result.Reason);
        }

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
            if (answer.StatusCode != HttpStatusCode.TooManyRequests || round == 2)
            {
                return answer;
            }

            TimeSpan wait = answer.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1);
            answer.Dispose();
            await Task.Delay(wait < LongestPause ? wait : LongestPause, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void AddData(List<Try> tries, ListedAddress route, string? key)
    {
        string name = route.Method + " " + route.Path;
        ListedField first = route.Takes[0];
        string right = Body(route, first, Valid(first));
        string value = JsonSerializer.Serialize(first.Name) + ":" + Valid(first);
        List<(string Label, string Body)> rows =
        [
            ("missing", "{}"), ("unknown", right[..^1] + ",\"agni_unknown_field\":true}"), ("doubled", right[..^1] + "," + value + "}"),
            ("broken JSON", right[..^1]), ("too deep", right[..^1] + ",\"agni_unknown_field\":" + new string('[', 40) + "0" + new string(']', 40) + "}"),
        ];
        foreach (ListedField field in route.Takes)
        {
            rows.Add(($"wrong kind in {field.Name}", Body(route, field, field.Kind == ListedField.TextKind ? "7" : "\"seven\"")));
            if (field.Kind == ListedField.TextKind && field.Least is > 0 and <= LongestText)
            {
                rows.Add(($"too short {field.Name}", Body(route, field, Text(field.Least - 1))));
            }

            if (field.Kind == ListedField.TextKind && field.Most < LongestText)
            {
                rows.Add(($"too long {field.Name}", Body(route, field, Text(field.Most + 1))));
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

        foreach ((string label, string body) in rows.Where(row => Encoding.UTF8.GetByteCount(row.Body) <= route.MostBytes))
        {
            tries.Add(new Try(label + ": " + name, route.Method, route.Path, body, key, WrongData));
        }

        if (route.MostBytes <= 1_048_576)
        {
            tries.Add(new Try("too many bytes: " + name, route.Method, route.Path, right + new string(' ', route.MostBytes), key, TooLarge));
        }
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

    private static async Task<JsonDocument> ReadAsync(string path, CancellationToken cancellationToken)
    {
        await using FileStream file = LogFile.OpenRead(path);
        if (file.Length > 1_048_576)
        {
            throw new InvalidOperationException("The private file is too large.");
        }

        return await JsonDocument.ParseAsync(file, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ReadTextAsync(string path, long start, CancellationToken cancellationToken)
    {
        await using FileStream file = LogFile.OpenRead(path);
        if (start > file.Length || file.Length - start > 20_000_000)
        {
            throw new IOException("The security log moved or grew too much during the test.");
        }

        file.Position = start;
        using StreamReader reader = new(file);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }
}
