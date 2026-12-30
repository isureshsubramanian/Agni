using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Front;

namespace AgniWeb.Tests.Front;

internal static class CopyTests
{
    private static readonly string[] OurFolders = ["agniweb-door-*", "agniweb-front-*"];
    private static readonly string[] PidList = ["-axo", "pid=,ppid="];

    [Test]
    private static async Task Only_our_own_copy_gets_in_with_its_word(CancellationToken cancellationToken)
    {
        await using RunningSite site = await RunningSite.OpenAsync("words", byStarter: false, cancellationToken);
        string stolen = Path.Combine(site.Folder, WordAttack.StolenName);
        await RunningSite.WaitAsync(() => File.Exists(stolen), 20, "the attack from inside", cancellationToken);
        string[] parts = await File.ReadAllLinesAsync(stolen, cancellationToken);
        Check.True(OperatingSystem.IsWindows() || File.GetUnixFileMode(Path.GetDirectoryName(parts[0])!) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), "the private folder is open to others");
        if (Peer.CanTell)
        {
            Check.Equal("closed 0", await WordAttack.TryAsync(parts[0], WordAttack.Framed(Convert.FromHexString(parts[1])), cancellationToken), "the right word from another process");
        }

        await CrowdAtTheDoorAsync(parts[0], cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(site.Folder, "go"), "", cancellationToken);
        string result = Path.Combine(site.Folder, WordAttack.ResultName);
        await RunningSite.WaitAsync(() => File.Exists(result), 20, "the result of the attack", cancellationToken);
        await Task.Delay(100, cancellationToken);
        Check.SameItems(["wrong closed 0", "empty closed 0", "short closed 0", "huge closed 0", "late closed 5", "twice closed 0"], await File.ReadAllLinesAsync(result, cancellationToken));
        string log = await site.LogAsync(cancellationToken);
        foreach (string reason in new[] { "it said a wrong or used word", "it went away or said no word of the right size", "it did not say its word in time", "too many unknown connections at once" })
        {
            Check.Contains(reason, log);
        }

        Check.True(!Peer.CanTell || log.Contains("it said the word of another process", StringComparison.Ordinal), "the other process was not reported");
        Check.DoesNotContain(parts[1], log + site.Screen);
        Check.Equal(200, await site.GetAsync("/hello", cancellationToken));
    }

    [Test]
    private static async Task A_copy_that_misbehaves_hurts_only_its_visitor(CancellationToken cancellationToken)
    {
        (string Path, string? Reason)[] sizes =
        [
            ("/wire-large", "the program answered with status 500"),
            ("/answer-at", null),
            ("/answer-over", "the answer is too large"),
        ];
        string settings = FormattableString.Invariant($"copies = 1\nanswer_bytes = {WireProgram.AnswerBytes}");
        foreach ((string path, string? reason) in sizes)
        {
            await using RunningSite site = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken, settings: settings);
            Check.Equal(200, await site.GetAsync("/hello", cancellationToken), "before " + path);
            int copy = site.Copies().Single();
            using HttpResponseMessage response = await site.Client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken);
            Check.Equal(reason is null ? 200 : 500, (int)response.StatusCode, path);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (reason is null)
            {
                Check.Equal(WireProgram.AnswerBytes, Encoding.UTF8.GetByteCount(body), path);
                Check.Equal(WireProgram.GreetingOfSize(WireProgram.AnswerBytes), body, path);
                continue;
            }

            Check.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType, path);
            string number = response.Headers.GetValues("X-Request-Number").Single();
            Check.Equal(9, number.Length, path);
            JsonElement failure = JsonElement.Parse(body);
            Check.Equal(500, failure.GetProperty("status").GetInt32(), path);
            Check.Equal("Something went wrong.", failure.GetProperty("title").GetString(), path);
            Check.Equal(number, failure.GetProperty("request").GetString(), path);

            Check.Equal(200, await site.GetAsync("/hello", cancellationToken), "after " + path);
            await LoggedAsync(site, $"\"request\":\"{number}\"", cancellationToken);
            string[] lines = (await site.LogAsync(cancellationToken)).Split('\n');
            Check.Equal(0, lines.Count(static line => line.Contains("\"event\":\"WEB-0801\"", StringComparison.Ordinal)), path + ": WEB-0801 lines");
            Check.SameItems([copy], site.Copies(), "the copy after " + path);
            string[] failed = [.. lines.Where(static line => line.Contains("\"event\":\"WEB-0900\"", StringComparison.Ordinal))];
            Check.Equal(1, failed.Length, path);
            JsonElement entry = JsonElement.Parse(failed[0]);
            Check.Equal(number, entry.GetProperty("request").GetString(), path);
            Check.Equal(reason, entry.GetProperty("detail").GetString(), path);
        }

        await using RunningSite raw = await RunningSite.OpenAsync("raw", byStarter: false, cancellationToken);
        await using RunningSite real = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken);
        (RunningSite Site, string Path, bool IsEnded)[] rows =
        [
            (raw, "/size", true), (raw, "/less", true), (raw, "/json", true), (raw, "/tag", true), (raw, "/status", true),
            (real, "/end", true), (real, "/status", false),
        ];
        foreach ((RunningSite site, string path, bool isEnded) in rows)
        {
            int[] before = site.Copies();
            Check.Equal(500, await site.GetAsync(path, cancellationToken), path);
            await RunningSite.WaitAsync(() => before.Except(site.Copies()).Count() == (isEnded ? 1 : 0), 10, $"{path}: the copy is ended", cancellationToken);
            Check.Equal(200, await site.GetAsync("/hello", cancellationToken), "after " + path);
        }

        int[] early = [.. await Task.WhenAll(Enumerable.Range(0, 16).Select(person => real.GetAsync("/after", cancellationToken, person)))];
        Check.SameItems(Enumerable.Repeat(200, 16), early, "questions that come before the program asks for them");
        await LateAnswerAsync(raw, 19, cancellationToken);
        await LateAnswerAsync(real, 15, cancellationToken);
        int idle = real.Copies()[0];
        using (Process one = Process.GetProcessById(idle))
        {
            one.Kill();
        }

        await RunningSite.WaitAsync(() => !real.Copies().Contains(idle) && real.Copies().Length == new Settings().Copies, 10, "a killed idle copy is replaced", cancellationToken);
        Check.Equal(200, await real.GetAsync("/hello", cancellationToken), "after a killed idle copy");
        int[] busy = real.Copies();
        await LeaveAsync(real, "/hang", cancellationToken);
        await RunningSite.WaitAsync(() => busy.Except(real.Copies()).Any(), 10, "the copy of the visitor who left is ended", cancellationToken);
        await RunningSite.WaitAsync(() => real.Copies().Length == new Settings().Copies, 10, "ended copies are replaced", cancellationToken);
        await LoggedAsync(real, "the visitor left or the time was over", cancellationToken);
        await LoggedAsync(real, "\"detail\":\"the visitor left\"", cancellationToken);
        long begin = Stopwatch.GetTimestamp();
        Check.Equal(503, await real.GetAsync("/hang", cancellationToken), "the time is over");
        Check.True(Stopwatch.GetElapsedTime(begin).TotalSeconds < new Settings().RequestSeconds + 3, "the time limit came too late");
    }

    [Test]
    private static async Task Nothing_is_left_running_when_a_part_is_killed(CancellationToken cancellationToken)
    {
        (bool ByStarter, string Mode, string? Busy)[] rows =
        [
            (true, "serve", null), (true, "serve", "/hang"), (false, "serve", null), (false, "serve", "/hang"), (false, "late", null),
        ];
        string temporary = Directory.CreateTempSubdirectory("t-").FullName;
        await Task.WhenAll(rows.Select(row => KillAsync(row.ByStarter, row.Mode, row.Busy, temporary, cancellationToken)));
        string[] left = LeftOver(temporary);
        Check.True(left.Length >= rows.Length, "the killed runs left no folder to clean");
        string foreign = Directory.CreateDirectory(Path.Combine(temporary, "agniweb-door-foreign")).FullName;
        try
        {
            await using RunningSite used = await RunningSite.OpenAsync("serve", byStarter: true, cancellationToken, temporary);
            string[] inUse = [.. LeftOver(temporary).Except(left)];
            await using RunningSite next = await RunningSite.OpenAsync("serve", byStarter: true, cancellationToken, temporary);
            Check.Equal(0, left.Count(Directory.Exists), "left-over folders after the next start");
            Check.True(inUse.Length > 0 && inUse.All(Directory.Exists), "a running website lost its folder");
            Check.Equal(200, await used.GetAsync("/hello", cancellationToken), "a running website");
            Check.True(Directory.Exists(foreign), "a folder without our mark was removed");
        }
        finally
        {
            Directory.Delete(temporary, recursive: true);
        }
    }

    [Test]
    private static async Task A_program_that_ends_at_its_start_stops_the_website(CancellationToken cancellationToken)
    {
        await using RunningSite site = await RunningSite.StartAsync("end", byStarter: true, cancellationToken);
        await site.NothingLeftAsync(20, "a program that ends at its start", cancellationToken);
        Check.Equal(1, site.First.ExitCode);
        Check.Contains("The website stopped: the program ends again and again right after its start.", site.Screen);
        Check.DoesNotContain("website is running", site.Screen);
        string log = await site.LogAsync(cancellationToken);
        Check.Contains("exit code 3", log);
        Check.Contains("\"weight\":\"Alarm\"", log);
    }

    [Test(TimeoutSeconds = 120)]
    private static async Task A_visitor_never_gets_the_answer_of_another(CancellationToken cancellationToken)
    {
        await using RunningSite site = await RunningSite.OpenAsync("serve", byStarter: true, cancellationToken);
        ConcurrentBag<int> seen = [];
        using CancellationTokenSource over = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task trouble = Task.WhenAll(Enumerable.Range(0, 3).Select(_ => TroubleAsync(site, over.Token)));
        await Task.WhenAll(Enumerable.Range(0, WireProgram.People).Select(person => VisitAsync(site, person, seen, cancellationToken)));
        await over.CancelAsync();
        await trouble.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Check.Equal(1000, seen.Count(static status => status == 200), "right answers");
        Check.Equal(0, seen.Count(static status => status is not (200 or 503)), "other statuses");
        int ended = (await site.LogAsync(cancellationToken)).Split('\n').Count(static line => line.Contains("WEB-0801", StringComparison.Ordinal));
        Check.True(ended >= 5, $"only {ended} copies ended in between");
    }

    [Test]
    private static async Task A_clean_stop_lets_running_requests_finish(CancellationToken cancellationToken)
    {
        await Task.WhenAll(StopAsync(bySignal: !OperatingSystem.IsWindows(), cancellationToken), StopAsync(bySignal: false, cancellationToken), StopWithHangAsync(cancellationToken));
    }

    [Test]
    private static async Task Requests_wait_in_order_and_not_for_long(CancellationToken cancellationToken)
    {
        WaitingLine line = new(4);
        TimeSpan longest = TimeSpan.FromSeconds(20);
        Copy[] copies = [new(), new(), new(), new()];
        Task<Copy>[] waiting = [.. Enumerable.Range(0, 4).Select(_ => line.TakeAsync(false, longest, cancellationToken))];
        await RefusedAsync(line.TakeAsync(false, longest, cancellationToken), "too many requests wait for a copy");
        Task<Copy> again = line.TakeAsync(true, longest, cancellationToken);
        foreach (Copy copy in copies)
        {
            line.Give(copy);
        }

        Check.SameItems([0, 1, 2, 3], new[] { again, waiting[0], waiting[1], waiting[2] }.Select(taken => Array.IndexOf(copies, taken.Result)), "the order");
        line.Give(copies[0]);
        Check.Equal(copies[0], await waiting[3]);
        await RefusedAsync(line.TakeAsync(false, TimeSpan.FromMilliseconds(100), cancellationToken), "no copy was free in time");

        await using RunningSite site = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken);
        using CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task[] busy = [.. Enumerable.Range(0, new Settings().Copies).Select(person => site.GetAsync("/hang", leave.Token, person))];
        await Task.Delay(500, cancellationToken);
        long begin = Stopwatch.GetTimestamp();
        Check.Equal(503, await site.GetAsync("/hello", cancellationToken));
        Check.Equal(5, (int)Math.Round(Stopwatch.GetElapsedTime(begin).TotalSeconds), "seconds of waiting");
        await leave.CancelAsync();
        await Task.WhenAll(busy).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await LoggedAsync(site, "no copy was free in time", cancellationToken);
    }

    private static async Task LoggedAsync(RunningSite site, string text, CancellationToken cancellationToken)
    {
        for (int i = 0; i < 100 && !(await site.LogAsync(cancellationToken)).Contains(text, StringComparison.Ordinal); i++)
        {
            await Task.Delay(20, cancellationToken);
        }

        Check.Contains(text, await site.LogAsync(cancellationToken));
    }

    private static async Task RefusedAsync(Task<Copy> task, string reason)
    {
        try
        {
            await task;
        }
        catch (BusyException problem)
        {
            Check.Equal(reason, problem.Message);
            return;
        }

        Check.Fail("Not refused: " + reason);
    }

    private static async Task CrowdAtTheDoorAsync(string place, CancellationToken cancellationToken)
    {
        List<NetworkStream> crowd = [];
        for (int i = 0; i < 20; i++)
        {
            crowd.Add(await WordAttack.ConnectAsync(place, cancellationToken));
        }

        int closed = 0;
        foreach (NetworkStream one in crowd)
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(100);
            try
            {
                closed += await one.ReadAsync(new byte[1], limit.Token) == 0 ? 1 : 0;
            }
            catch (OperationCanceledException)
            {
                continue;
            }
        }

        crowd.ForEach(static one => one.Dispose());
        await Task.Delay(200, cancellationToken);
        Check.Equal(20 - new Settings().Copies - 4, closed, "unknown connections closed at once");
    }

    private static async Task LateAnswerAsync(RunningSite site, int least, CancellationToken cancellationToken)
    {
        for (int i = 0; i < 5; i++)
        {
            Check.Equal(200, await site.GetAsync("/twice", cancellationToken));
        }

        int right = 0;
        for (int i = 0; i < 20; i++)
        {
            using HttpResponseMessage response = await site.Client.GetAsync("/hello", cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            Check.True(!body.Contains("another", StringComparison.Ordinal) && !body.Contains("second", StringComparison.Ordinal), "a second answer reached another visitor");
            right += response.IsSuccessStatusCode ? 1 : 0;
        }

        Check.True(right >= least, $"a second answer spoiled {20 - right} other requests");
    }

    private static async Task LeaveAsync(RunningSite site, string path, CancellationToken cancellationToken)
    {
        using CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        leave.CancelAfter(300);
        await ((Task)site.GetAsync(path, leave.Token)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static async Task KillAsync(bool byStarter, string mode, string? busy, string temporary, CancellationToken cancellationToken)
    {
        string what = $"{(byStarter ? "starter" : "front")} killed, {mode} {busy}";
        await using RunningSite site = mode == "late"
            ? await RunningSite.StartAsync(mode, byStarter, cancellationToken, temporary)
            : await RunningSite.OpenAsync(mode, byStarter, cancellationToken, temporary);
        await RunningSite.WaitAsync(() => site.Copies().Length == new Settings().Copies, 20, what + ": all copies run", cancellationToken);
        Task request = busy is null ? Task.CompletedTask : site.GetAsync(busy, cancellationToken);
        await Task.Delay(300, cancellationToken);
        site.First.Kill();
        await site.NothingLeftAsync(30, what, cancellationToken);
        await request.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static string[] LeftOver(string temporary) =>
        [.. OurFolders.SelectMany(name => Directory.GetDirectories(temporary, name)).Where(static folder => File.Exists(Path.Combine(folder, "in-use")))];

    private static async Task VisitAsync(RunningSite site, int person, ConcurrentBag<int> seen, CancellationToken cancellationToken)
    {
        for (int right = 0; right < 10;)
        {
            string body = $$"""{"value":"{{Guid.NewGuid()}}"}""";
            using HttpRequestMessage request = new(HttpMethod.Post, "/echo") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new("Bearer", site.Key(person));
            using HttpResponseMessage response = await site.Client.SendAsync(request, cancellationToken);
            string answer = await response.Content.ReadAsStringAsync(cancellationToken);
            seen.Add((int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                right++;
            }
            else
            {
                await Task.Delay(300, cancellationToken);
            }

            Check.True((int)response.StatusCode != 200 || answer == body, "a visitor got the answer of another");
        }
    }

    private static async Task TroubleAsync(RunningSite site, CancellationToken cancellationToken)
    {
        while (true)
        {
            await site.GetAsync("/end", cancellationToken);
            await LeaveAsync(site, "/slow", cancellationToken);
        }
    }

    private static async Task StopAsync(bool bySignal, CancellationToken cancellationToken)
    {
        await using RunningSite site = await RunningSite.OpenAsync("serve", byStarter: true, cancellationToken);
        await RunningSite.WaitAsync(() => site.Copies().Length == new Settings().Copies, 20, "all copies run", cancellationToken);
        Task<int>[] running = [.. Enumerable.Range(0, 5).Select(_ => site.GetAsync("/slow", cancellationToken))];
        await Task.Delay(500, cancellationToken);
        if (bySignal)
        {
            await SignalAllAsync(site, cancellationToken);
        }
        else
        {
            site.First.Kill();
        }

        await Task.Delay(300, cancellationToken);
        await NewRequestIsRefusedAsync(site, cancellationToken);
        Check.SameItems(Enumerable.Repeat(200, 5), await Task.WhenAll(running), "running requests");
        await site.NothingLeftAsync(15, "a clean stop", cancellationToken);
        Check.True(!bySignal || site.First.ExitCode == 0, $"exit code {site.First.ExitCode}: {site.Screen}");
        string[] log = (await site.LogAsync(cancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check.Equal(5, log.Count(static line => line.Contains("GET /slow", StringComparison.Ordinal) && line.Contains("WEB-0200", StringComparison.Ordinal)), "answers in the log");
        Check.Contains("WEB-0102", log[^1]);
    }

    private static async Task StopWithHangAsync(CancellationToken cancellationToken)
    {
        await using RunningSite site = await RunningSite.OpenAsync("serve", byStarter: false, cancellationToken);
        Task hang = site.GetAsync("/hang", cancellationToken);
        await Task.Delay(500, cancellationToken);
        long begin = Stopwatch.GetTimestamp();
        site.First.StandardInput.Close();
        await site.NothingLeftAsync(28, "a stop with a hanging request", cancellationToken);
        Check.True(Stopwatch.GetElapsedTime(begin).TotalSeconds is > 19 and < 28, "the running request did not get 20 seconds");
        await hang.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Check.Equal(0, site.First.ExitCode);
        string[] log = (await site.LogAsync(cancellationToken)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check.Equal(1, log.Count(static line => line.Contains("GET /hang", StringComparison.Ordinal)), "the hanging request in the log");
        Check.Contains("WEB-0102", log[^1]);
    }

    private static async Task NewRequestIsRefusedAsync(RunningSite site, CancellationToken cancellationToken)
    {
        using HttpClient other = new() { BaseAddress = site.Client.BaseAddress };
        try
        {
            using HttpResponseMessage response = await other.GetAsync("/hello", cancellationToken);
            Check.Fail("a new request was served after the stop");
        }
        catch (HttpRequestException)
        {
            return;
        }
    }

    private static async Task SignalAllAsync(RunningSite site, CancellationToken cancellationToken)
    {
        ProcessResult list = await ProcessRun.RunAsync("ps", PidList, site.Folder, null, cancellationToken);
        string starter = site.First.Id.ToString(CultureInfo.InvariantCulture);
        string front = list.Output.Split('\n').Select(static line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)).First(pair => pair.Length == 2 && pair[1] == starter)[0];
        string[] all = [starter, front, .. site.Copies().Select(static number => number.ToString(CultureInfo.InvariantCulture))];
        await ProcessRun.RunAsync("kill", ["-INT", .. all], site.Folder, null, cancellationToken);
        await ProcessRun.RunAsync("kill", ["-TERM", .. all], site.Folder, null, cancellationToken);
    }
}
