using System.Diagnostics;
using System.Text.Json;
using Agni.TestRunner;

namespace AgniWeb.Tests;

internal sealed class WebSite : IAsyncDisposable
{
    private readonly Process front;
    private readonly List<string> lines;

    private WebSite(Process front, List<string> lines, int port, IReadOnlyDictionary<string, string> keys, string folder)
    {
        this.front = front;
        this.lines = lines;
        Port = port;
        Keys = keys;
        Folder = folder;
        Client = new HttpClient(Loopback.Handler()) { BaseAddress = new Uri($"http://localhost:{port}"), Timeout = TimeSpan.FromSeconds(40) };
    }

    public static Site Usual { get; } = new(
        0,
        [
            new("GET", "/hello", SiteAddress.Everybody, [], [Greeting], 0),
            new("GET", "/slow", SiteAddress.Everybody, [], [Greeting], 0),
            new("GET", "/end", SiteAddress.Everybody, [], [Greeting], 0),
            new("GET", "/extra", SiteAddress.Everybody, [], [Greeting], 0),
            new("GET", "/staff", "staff", [], [Greeting], 0),
            new("POST", "/echo", SiteAddress.SignedIn, Note, Note, 10_000),
        ],
        [new("ann", []), new("ben", []), new("sue", ["staff"])]);

    public int Port { get; }

    public int ProcessId => front.Id;

    public string Folder { get; }

    public HttpClient Client { get; }

    public IReadOnlyDictionary<string, string> Keys { get; }

    public IReadOnlyList<string> Screen
    {
        get
        {
            lock (lines)
            {
                return [.. lines];
            }
        }
    }

    private static Field Greeting => new("greeting", Field.TextKind, 0, 200, false);

    private static Field[] Note => [new("title", Field.TextKind, 1, 100, false), new("count", Field.NumberKind, 0, 1000, false)];

    public static async Task<WebSite> OpenAsync(CancellationToken cancellationToken, Site? site = null, string settings = "copies = 2", Func<string, Task>? prepare = null)
    {
        (Process front, List<string> lines, string folder) = await StartAsync(site ?? Usual, settings, cancellationToken, prepare).ConfigureAwait(false);
        int people = (site ?? Usual).People.Count;
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            string[] seen;
            lock (lines)
            {
                seen = [.. lines];
            }

            string? open = seen.FirstOrDefault(static line => line.Contains(" http://localhost:", StringComparison.Ordinal));
            string[] keys = [.. seen.Where(static line => line.StartsWith("Key of ", StringComparison.Ordinal))];
            if (open is not null && keys.Length == people)
            {
                int port = new Uri(open.Split(' ').First(static word => word.StartsWith("http:", StringComparison.Ordinal))).Port;
                return new WebSite(front, lines, port, keys.ToDictionary(static line => line.Split(' ')[2].TrimEnd(':'), static line => line.Split(' ')[3]), folder);
            }

            if (front.HasExited)
            {
                Check.Fail("The front program ended: " + string.Join(" | ", seen));
            }

            await Task.Delay(20, wait.Token).ConfigureAwait(false);
        }
    }

    public static async Task<(int ExitCode, string Screen, string Folder)> RefusedAsync(Site site, string settings, CancellationToken cancellationToken)
    {
        (Process front, List<string> lines, string folder) = await StartAsync(site, settings, cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await front.WaitForExitAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            front.Kill(entireProcessTree: true);
            Check.Fail("The front program started although it had to refuse.");
        }

        lock (lines)
        {
            return (front.ExitCode, string.Join('\n', lines), folder);
        }
    }

    public async Task<(int Status, string Body)> SendAsync(string method, string path, string? person, string? body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), path);
        if (person is not null)
        {
            request.Headers.Authorization = new("Bearer", Keys[person]);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<JsonElement>> LogAsync(string? kind, CancellationToken cancellationToken)
    {
        await using FileStream file = new(Path.Combine(Folder, "logs", "security.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(file);
        string text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return [.. text[..(text.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => JsonElement.Parse(line)).Where(line => kind is null || line.GetProperty("event").GetString() == kind)];
    }

    public void AskToStop() => front.StandardInput.Close();

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        AskToStop();
        using CancellationTokenSource wait = new(TimeSpan.FromSeconds(10));
        try
        {
            await front.WaitForExitAsync(wait.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            front.Kill(entireProcessTree: true);
        }

        front.Dispose();
        Directory.Delete(Folder, recursive: true);
    }

    private static async Task<(Process Front, List<string> Lines, string Folder)> StartAsync(Site site, string settings, CancellationToken cancellationToken, Func<string, Task>? prepare = null)
    {
        string folder = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
        await (prepare?.Invoke(folder) ?? Task.CompletedTask).ConfigureAwait(false);
        string self = Path.Combine(AppContext.BaseDirectory, "AgniWeb.Tests.dll");
        StartOrder order = new(site, settings, folder, ProcessRun.DotnetPath(), [self, "--copy"]);
        ProcessStartInfo start = new(ProcessRun.DotnetPath()) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "agniweb-front.dll"));
        Process front = Process.Start(start) ?? throw new InvalidOperationException("The front program did not start.");
        List<string> lines = [];
        void Keep(object sender, DataReceivedEventArgs received)
        {
            if (received.Data is { } line)
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            }
        }

        front.OutputDataReceived += Keep;
        front.ErrorDataReceived += Keep;
        front.BeginOutputReadLine();
        front.BeginErrorReadLine();
        await Frame.WriteAsync(front.StandardInput.BaseStream, JsonSerializer.SerializeToUtf8Bytes(order, WireJson.Default.StartOrder), cancellationToken).ConfigureAwait(false);
        return (front, lines, folder);
    }
}
