using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Agni.TestRunner;

namespace AgniWeb.Tests.Traps;

internal sealed record RawReply(int Status, IReadOnlyList<(string Name, string Value)> Headers, string Body)
{
    public string Header(string name) =>
        string.Join(" | ", Headers.Where(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(static one => one.Value));
}

internal sealed class TrapSite : IAsyncDisposable
{
    private readonly Process front;
    private readonly List<string> lines;

    private TrapSite(Process front, List<string> lines, int port, IReadOnlyDictionary<string, string> keys, string folder)
    {
        this.front = front;
        this.lines = lines;
        Port = port;
        Keys = keys;
        Folder = folder;
        Client = new HttpClient(Loopback.Handler()) { BaseAddress = new Uri($"http://localhost:{port}"), Timeout = TimeSpan.FromSeconds(40) };
    }

    public int Port { get; }

    public string Folder { get; }

    public HttpClient Client { get; }

    public IReadOnlyDictionary<string, string> Keys { get; }

    public static async Task<TrapSite> OpenAsync(string folder, CancellationToken cancellationToken, Site? site = null, string settings = "copies = 2")
    {
        (Process front, List<string> lines) = await StartAsync(folder, site ?? WebSite.Usual, settings, cancellationToken).ConfigureAwait(false);
        int people = (site ?? WebSite.Usual).People.Count;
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
                return new TrapSite(front, lines, port, keys.ToDictionary(static line => line.Split(' ')[2].TrimEnd(':'), static line => line.Split(' ')[3]), folder);
            }

            if (front.HasExited)
            {
                Check.Fail("The front program ended: " + string.Join(" | ", seen));
            }

            await Task.Delay(20, wait.Token).ConfigureAwait(false);
        }
    }

    public static async Task<(int ExitCode, string Screen)> RefusedAsync(string folder, CancellationToken cancellationToken, Site? site = null, string settings = "copies = 2")
    {
        (Process front, List<string> lines) = await StartAsync(folder, site ?? WebSite.Usual, settings, cancellationToken).ConfigureAwait(false);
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
            return (front.ExitCode, string.Join('\n', lines));
        }
    }

    public async Task<RawReply> SendRawAsync(string method, string target, string? key, string? body, CancellationToken cancellationToken)
    {
        List<string> head =
        [
            $"{method} {target} HTTP/1.1",
            $"Host: localhost:{Port}",
            "Connection: close",
        ];
        if (key is not null)
        {
            head.Add($"Authorization: Bearer {key}");
        }

        if (body is not null)
        {
            head.Add("Sec-Fetch-Site: same-origin");
            head.Add("Content-Type: application/json");
            head.Add($"Content-Length: {Encoding.UTF8.GetByteCount(body)}");
        }

        string message = string.Join("\r\n", [.. head, "", body ?? ""]);
        using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, Port), cancellationToken).ConfigureAwait(false);
        await using NetworkStream stream = new(socket);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(message), cancellationToken).ConfigureAwait(false);
        using MemoryStream all = new();
        await stream.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
        string text = Encoding.UTF8.GetString(all.ToArray());
        string[] parts = text.Split("\r\n\r\n", 2);
        string[] headerLines = parts[0].Split("\r\n");
        return new RawReply(
            int.Parse(headerLines[0].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture),
            [.. headerLines[1..].Select(static line => (line.Split(':', 2)[0], line.Split(':', 2)[1].Trim()))],
            parts[1]);
    }

    public async Task<IReadOnlyList<JsonElement>> LogAsync(string? kind, CancellationToken cancellationToken)
    {
        await using FileStream file = new(Path.Combine(Folder, "logs", "security.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using StreamReader reader = new(file);
        string text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => JsonElement.Parse(line)).Where(line => kind is null || line.GetProperty("event").GetString() == kind)];
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        front.StandardInput.Close();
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
    }

    private static async Task<(Process Front, List<string> Lines)> StartAsync(string folder, Site site, string settings, CancellationToken cancellationToken)
    {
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
        return (front, lines);
    }
}
