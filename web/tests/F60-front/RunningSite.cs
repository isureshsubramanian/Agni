using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Agni.TestRunner;

namespace AgniWeb.Tests.Front;

internal sealed class RunningSite : IAsyncDisposable
{
    private static readonly string[] TemporaryNames = ["TMPDIR", "TMP", "TEMP"];

    private readonly List<string> lines = [];
    private readonly Process first;
    private readonly Task output;
    private readonly bool byStarter;

    private RunningSite(Process first, string folder, bool byStarter)
    {
        this.byStarter = byStarter;
        this.first = first;
        Folder = folder;
        output = Task.WhenAll(KeepAsync(first.StandardOutput), KeepAsync(first.StandardError));
    }

    public string Folder { get; }

    public Process First => first;

    public HttpClient Client { get; } = new(Loopback.Handler()) { Timeout = TimeSpan.FromSeconds(50) };

    public string Screen
    {
        get
        {
            lock (lines)
            {
                return string.Join('\n', lines);
            }
        }
    }

    public static async Task<RunningSite> StartAsync(string mode, bool byStarter, CancellationToken cancellationToken, string? temporary = null, string settings = "")
    {
        string folder = Directory.CreateTempSubdirectory("agniweb-test-").FullName;
        if (settings.Length > 0)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "web.settings"), settings, cancellationToken).ConfigureAwait(false);
        }

        string self = Path.Combine(AppContext.BaseDirectory, "AgniWeb.Tests.dll");
        ProcessStartInfo start = new(ProcessRun.DotnetPath()) { WorkingDirectory = folder, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string name in TemporaryNames.Where(_ => temporary is not null))
        {
            start.Environment[name] = temporary;
        }

        start.ArgumentList.Add(byStarter ? self : Path.Combine(AppContext.BaseDirectory, "agniweb-front.dll"));
        if (byStarter)
        {
            start.ArgumentList.Add("--wire");
            start.ArgumentList.Add(mode);
        }

        RunningSite site = new(Process.Start(start) ?? throw new InvalidOperationException("The program did not start."), folder, byStarter);
        if (!byStarter)
        {
            StartOrder order = new(WireProgram.Site, "", folder, ProcessRun.DotnetPath(), [self, "--wire", mode]);
            await Frame.WriteAsync(site.first.StandardInput.BaseStream, JsonSerializer.SerializeToUtf8Bytes(order, WireJson.Default.StartOrder), cancellationToken).ConfigureAwait(false);
        }

        return site;
    }

    public static async Task<RunningSite> OpenAsync(string mode, bool byStarter, CancellationToken cancellationToken, string? temporary = null, string settings = "")
    {
        RunningSite site = await StartAsync(mode, byStarter, cancellationToken, temporary, settings).ConfigureAwait(false);
        string last = $"Key of p{WireProgram.People - 1}:";
        await WaitAsync(() => site.output.IsCompleted || site.Screen.Contains(last, StringComparison.Ordinal), 20, "the website is open", cancellationToken).ConfigureAwait(false);
        if (!site.Screen.Contains(last, StringComparison.Ordinal))
        {
            string screen = site.Screen;
            await site.DisposeAsync().ConfigureAwait(false);
            Check.Fail("The website did not open: " + screen);
        }

        site.Client.BaseAddress = new Uri(site.Screen.Split('\n').First(static line => line.Contains(" http://localhost:", StringComparison.Ordinal)).Split(' ').First(static word => word.StartsWith("http:", StringComparison.Ordinal)));
        return site;
    }

    public static async Task WaitAsync(Func<bool> isSo, int seconds, string what, CancellationToken cancellationToken)
    {
        long begin = Stopwatch.GetTimestamp();
        while (!isSo())
        {
            Check.True(Stopwatch.GetElapsedTime(begin).TotalSeconds < seconds, $"This did not happen within {seconds} seconds: {what}");
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    public string Key(int person) =>
        Screen.Split('\n').First(line => line.StartsWith($"Key of p{person}:", StringComparison.Ordinal)).Split(' ')[3];

    public int[] Copies() =>
        [.. Directory.GetFiles(Folder, "copy-*").Select(static file => int.Parse(Path.GetFileName(file)[5..], CultureInfo.InvariantCulture)).Where(IsRunning)];

    public async Task<int> GetAsync(string path, CancellationToken cancellationToken, int? person = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        if (person is { } number)
        {
            request.Headers.Authorization = new("Bearer", Key(number));
        }

        using HttpResponseMessage response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return (int)response.StatusCode;
    }

    public async Task<string> LogAsync(CancellationToken cancellationToken)
    {
        await using FileStream file = new(Path.Combine(Folder, "logs", "security.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(file);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task NothingLeftAsync(int seconds, string what, CancellationToken cancellationToken)
    {
        await WaitAsync(() => output.IsCompleted, seconds, $"{what}: every program has ended", cancellationToken).ConfigureAwait(false);
        Check.Equal(0, Copies().Length, what);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (byStarter)
        {
            first.Kill();
        }
        else
        {
            first.StandardInput.Close();
        }

        await output.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (!first.HasExited)
        {
            first.Kill(entireProcessTree: true);
        }

        first.Dispose();
        Directory.Delete(Folder, recursive: true);
    }

    private static bool IsRunning(int number)
    {
        try
        {
            using Process process = Process.GetProcessById(number);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private async Task KeepAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
        {
            lock (lines)
            {
                lines.Add(line);
            }
        }
    }
}
