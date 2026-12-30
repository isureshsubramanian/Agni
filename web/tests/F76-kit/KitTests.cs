using System.Text;
using System.Net;
using System.Net.Sockets;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Live;
using AgniWatch.Addresses;
using AgniWeb.Front;
using AgniWeb.Tests.Limits;
using AgniWeb.Tool;

namespace AgniWeb.Tests.Kit;

internal static class KitTests
{
    private const string TestKey = "KeyOfAnn";

    [Test]
    private static async Task A_missing_log_line_is_found(CancellationToken cancellationToken)
    {
        await Task.WhenAll(new (string Fault, int Code, string[] Told)[]
        {
            ("silent", 1, ["security log"]), ("inside", 1, ["inside details"]),
            ("limited", 0, ["Not tested: signed-in data: POST /hello. the limit of requests a minute was reached while a fitting key was searched.", "check(s) could NOT be made. They are listed above"]),
            ("long text", 1, ["Not tested: too long title: POST /hello.", "Not tested: keys in the log. no key was used", "Passed: too short title", "Not tested: too deep: POST /hello.", "3 check(s) could NOT be made."]),
            ("open door", 1, ["It was not stopped at the door (answer 422)."]),
        }.Select(async row =>
        {
            string root = PrivateTestFolder.Create("agni-kit-");
            using TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            string logs = Path.Combine(root, "logs");
            await using FileEventLog kept = new(logs, "test");
            Task server = ServeAsync(listener, row.Fault, kept, stop.Token);
            try
            {
                string live = Path.Combine(logs, "live");
                LogFile.MakeFolder(live);
                Write(Path.Combine(live, "addresses.json"), "{\"port\":" + ((IPEndPoint)listener.LocalEndpoint).Port + ",\"folder\":" + System.Text.Json.JsonSerializer.Serialize(root) + ",\"addresses\":[{\"method\":\"POST\",\"path\":\"/hello\",\"access\":\"" + (row.Fault == "long text" ? "everybody" : "signed-in") + "\",\"takes\":[{\"name\":\"title\",\"kind\":\"text\",\"least\":1,\"most\":" + (row.Fault == "long text" ? 20_000 : 9) + ",\"personal\":false}],\"gives\":[],\"mostBytes\":100}]}");
                WriteSign(logs, DateTimeOffset.UtcNow, false);
                Write(Path.Combine(logs, "keys.json"), "{\"ann\":\"" + TestKey + "\"}");
                using StringReader input = new("yes\n");
                using StringWriter output = new();
                int code = await Attack.RunAsync(root, row.Fault == "limited" ? Path.Combine(logs, "keys.json") : null, input, output, cancellationToken);
                Check.Equal(row.Code, code, row.Fault + ": " + output);
                Check.True(row.Told.All(output.ToString().Contains), row.Fault + ": " + output);
            }
            finally
            {
                stop.Cancel();
                listener.Stop();
                await server;
                await kept.DisposeAsync();
                Directory.Delete(root, recursive: true);
            }
        }));
    }

    [Test]
    private static async Task A_usual_site_passes_and_planted_mistakes_are_found(CancellationToken cancellationToken)
    {
        Site open = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses.Select(static one => one.Path == "/staff" ? one with { Access = SiteAddress.Everybody } : one)] };
        Site wide = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses.Select(static one => one.Path == "/echo" ? one with { Takes = [one.Takes[0] with { Most = 200 }, one.Takes[1]] } : one)] };
        foreach ((string name, Site site, bool withKey, int code, string told) in new[]
        {
            ("usual", WebSite.Usual, true, 0, "Passed: too long title: POST /echo"), ("without a key file", WebSite.Usual, false, 0, "no key file was given"),
            ("a private address is open", open, true, 1, "Failed: stranger without a key: GET /staff"), ("a limit is missing", wide, true, 1, "Failed: too long title: POST /echo"),
        })
        {
            await using WebSite website = await WebSite.OpenAsync(cancellationToken, site);
            string logs = Path.Combine(website.Folder, "logs"), keys = Path.Combine(logs, "keys.json");
            await LimitSite.UntilAsync(() => new LiveFolder(logs).ReadState() is not null, 10, "the first sign of life", cancellationToken);
            ListedAddress[] planned = [.. WebSite.Usual.Addresses.Append(Vitals.Health).Select(AddressNotice.Listed)];
            Check.True(await AddressFiles.WriteAsync(logs, new AddressList(website.Port, website.Folder, planned), cancellationToken), "the planned list");
            Write(keys, "{\"ann\":\"" + website.Keys["ann"] + "\"}");
            using StringReader input = new("yes\n");
            using StringWriter output = new();
            int found = await Attack.RunAsync(website.Folder, withKey ? keys : null, input, output, cancellationToken);
            Check.Equal(code, found, name + ": " + output);
            Check.Contains(told, output.ToString());
            Check.DoesNotContain(website.Keys["ann"], output.ToString());
        }
    }

    [Test]
    private static async Task Healthy_websites_are_not_accused_and_others_not_touched(CancellationToken cancellationToken)
    {
        Site roles = WebSite.Usual with { Addresses = [.. WebSite.Usual.Addresses.Select(static one => one.Path == "/echo" ? one with { Access = "staff" } : one)] };
        await using WebSite website = await WebSite.OpenAsync(cancellationToken, roles, "copies = 2\nlog_folder = records");
        await using WebSite other = await WebSite.OpenAsync(cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(website.Folder, "web.settings"), "log_folder = records\n", cancellationToken);
        string logs = Path.Combine(website.Folder, "records"), keys = Path.Combine(website.Folder, "keys.json");
        await LimitSite.UntilAsync(() => new LiveFolder(logs).ReadState() is not null, 10, "the first sign of life", cancellationToken);
        Write(keys, $"{{\"ann\":\"{website.Keys["ann"]}\",\"sue\":\"{website.Keys["sue"]}\"}}");
        using CancellationTokenSource enough = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task busy = Task.Run(async () =>
        {
            while (!enough.IsCancellationRequested)
            {
                await website.SendAsync("GET", "/favicon", null, null, enough.Token);
                await Task.Delay(150, enough.Token);
            }
        }, CancellationToken.None);
        (int code, string text) = await RunAsync(website, keys, cancellationToken);
        await enough.CancelAsync();
        await busy.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Check.Equal(0, code, text);
        Check.Contains("Passed: too long title: POST /echo", text);
        Check.Contains("Passed: a person without the role staff: POST /echo", text);

        Write(keys, $"{{\"ann\":\"{new string('A', 64)}\"}}");
        (code, text) = await RunAsync(website, keys, cancellationToken);
        Check.Equal(0, code, text);
        Check.Contains("The website makes new keys at every start", text);
        Check.Contains("could NOT be made", text);

        await Switches.SwitchTests.SetAsync(website.Folder, ["read-only", "on", "--log", "records", "--why", "test"], cancellationToken);
        (code, text) = await RunAsync(website, null, cancellationToken);
        Check.Equal(2, code, text);
        Check.Contains("emergency switch is set (read-only on)", text);
        await Switches.SwitchTests.SetAsync(website.Folder, ["read-only", "off", "--log", "records", "--why", "test"], cancellationToken);

        int before = (await other.LogAsync("WEB-0402", cancellationToken)).Count;
        ListedAddress[] planned = [.. roles.Addresses.Select(AddressNotice.Listed)];
        Check.True(await AddressFiles.WriteAsync(logs, new AddressList(other.Port, website.Folder, planned), cancellationToken), "the wrong port");
        (code, text) = await RunAsync(website, keys, cancellationToken);
        Check.Equal(2, code, text);
        Check.Contains("does not write into this website's log", text);
        await Task.Delay(300, cancellationToken);
        Check.Equal(0, (await other.LogAsync("WEB-0400", cancellationToken)).Count, "no key and no try reaches another website");
        Check.True((await other.LogAsync("WEB-0402", cancellationToken)).Count - before <= 4, "only harmless questions");
    }

    private static async Task<(int Code, string Text)> RunAsync(WebSite website, string? keys, CancellationToken cancellationToken)
    {
        using StringReader input = new("yes\n");
        using StringWriter output = new();
        int code = await Attack.RunAsync(website.Folder, keys, input, output, cancellationToken);
        return (code, output.ToString());
    }

    [Test]
    private static async Task The_lock_refuses_other_places_and_old_signs(CancellationToken cancellationToken)
    {
        foreach ((string name, string folder, string time, bool stopped, string path) in new[]
        {
            ("another folder", "/another/place", DateTimeOffset.UtcNow.ToString("O"), false, "/hello"),
            ("old sign", "", DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O"), false, "/hello"),
            ("stopped", "", DateTimeOffset.UtcNow.ToString("O"), true, "/hello"),
            ("external address", "", DateTimeOffset.UtcNow.ToString("O"), false, "http://elsewhere/hello"),
        })
        {
            string root = PrivateTestFolder.Create("agni-kit-");
            try
            {
                string logs = Path.Combine(root, "logs");
                string live = Path.Combine(logs, "live");
                LogFile.MakeFolder(logs);
                LogFile.MakeFolder(live);
                string named = folder.Length == 0 ? root : folder;
                Write(Path.Combine(live, "addresses.json"), "{\"port\":5180,\"folder\":" + System.Text.Json.JsonSerializer.Serialize(named) + ",\"addresses\":[{\"method\":\"GET\",\"path\":" + System.Text.Json.JsonSerializer.Serialize(path) + ",\"access\":\"everybody\",\"takes\":[],\"gives\":[],\"mostBytes\":0}]}");
                WriteSign(logs, DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture), stopped);
                using StringReader input = new("yes\n");
                using StringWriter output = new();
                int code = await Attack.RunAsync(root, null, input, output, cancellationToken);
                Check.Equal(2, code, name);
                Check.Contains("did not start", output.ToString());
                Check.True(!Directory.Exists(Path.Combine(logs, "attack")), "No request or report may begin for " + name);
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    private static async Task Consent_must_be_the_word_yes(CancellationToken cancellationToken)
    {
        foreach (string answer in new[] { "", "no", "YES", "yes please" })
        {
            using StringReader input = new(answer + "\n");
            using StringWriter output = new();
            Check.Equal(2, await Attack.RunAsync("/missing", null, input, output, cancellationToken));
            Check.Contains("No test was run", output.ToString());
        }
    }

    private static void WriteSign(string logs, DateTimeOffset time, bool stopped)
    {
        LiveMeter meter = new([], new LiveTarget(100, 99), "1", TimeProvider.System);
        Check.True(new LiveFolder(logs).Write(meter.Now(true, stopped) with { Started = time, Time = time }), "the planted sign of life");
    }

    private static void Write(string path, string content)
    {
        using FileStream file = LogFile.CreatePrivate(path, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None });
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        file.Write(bytes);
    }

    private static async Task ServeAsync(TcpListener listener, string fault, FileEventLog kept, CancellationToken cancellationToken)
    {
        List<Task> calls = [];
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(cancellationToken);
                calls.Add(AnswerAsync(client, fault, kept, cancellationToken));
            }
        }
        catch (Exception problem) when (problem is OperationCanceledException or SocketException)
        {
            try
            {
                await Task.WhenAll(calls);
            }
            catch (Exception ended) when (ended is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
            }
        }
    }

    private static async Task AnswerAsync(TcpClient client, string fault, FileEventLog kept, CancellationToken cancellationToken)
    {
        using (client)
        using (StreamReader reader = new(client.GetStream(), leaveOpen: true))
        {
            string first = await reader.ReadLineAsync(cancellationToken) ?? "";
            int length = 0;
            bool known = false;
            while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } header)
            {
                length = header.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase) ? int.Parse(header.AsSpan(16), System.Globalization.CultureInfo.InvariantCulture) : length;
                known |= header.EndsWith(TestKey, StringComparison.Ordinal);
            }

            if (length > 0)
            {
                await reader.ReadBlockAsync(new char[length], cancellationToken);
            }
            bool health = first.Contains("/health", StringComparison.Ordinal);
            string number = System.Security.Cryptography.RandomNumberGenerator.GetString("23456789ABCD", 4) + "-" + System.Security.Cryptography.RandomNumberGenerator.GetString("23456789ABCD", 4);
            if (fault != "silent" && !health && !known || first.Contains("agni-self-test", StringComparison.Ordinal))
            {
                kept.Write(new Happening(Events.NoSuchAddress) { Request = number, Status = 404 });
            }

            (int status, string name) = health ? (200, "OK") : known ? (429, "Too Many Requests") : fault is "open door" or "long text" ? (422, "Unprocessable Content") : (401, "Unauthorized");
            string body = health ? "{\"healthy\":true}" : "{\"status\":" + status + ",\"title\":\"A key is needed.\",\"request\":\"" + number + "\"" + (fault == "inside" ? ",\"inside\":\"private\"}" : "}");
            string answer = "HTTP/1.1 " + status + " " + name + "\r\nRetry-After: 0\r\nContent-Type: application/json\r\nX-Request-Number: " + number + "\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body;
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(answer), cancellationToken);
        }
    }
}
