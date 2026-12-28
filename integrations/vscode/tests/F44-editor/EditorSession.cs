using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agni.TestRunner;

namespace Agni.Extension.Tests;

internal sealed class ServerErrorException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal sealed class EditorSession : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);

    private readonly Process _server;

    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> _waiting = new();

    private readonly ConcurrentDictionary<string, JsonArray> _diagnostics = new(StringComparer.Ordinal);

    private readonly SemaphoreSlim _writing = new(1, 1);

    private readonly Task _reading;

    private int _lastId;

    private EditorSession(Process server, string folder)
    {
        _server = server;
        Folder = folder;
        _reading = Task.Run(ReadAllAsync);
    }

    public string Folder { get; }

    public bool IsRunning => !_server.HasExited;

    public static async Task<EditorSession> StartAsync(string? sample, CancellationToken cancellationToken, bool initialize = true, bool sampleLibrary = false)
    {
        string folder = Path.Combine(Path.GetTempPath(), "agni-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        if (sample is not null)
        {
            foreach (string file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Samples", sample)))
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
        }

        string[] args = sampleLibrary
            ? [typeof(EditorSession).Assembly.Location, "--sample-library-server"]
            : [Path.Combine(AppContext.BaseDirectory, "agni-language-server.dll")];
        var start = new ProcessStartInfo(ProcessRun.DotnetPath(), args)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var session = new EditorSession(Process.Start(start) ?? throw new InvalidOperationException("The server did not start."), folder);
        if (initialize)
        {
            await session.RequestAsync("initialize", new JsonObject { ["capabilities"] = new JsonObject() }, cancellationToken).ConfigureAwait(false);
            await session.NotifyAsync("initialized", new JsonObject(), cancellationToken).ConfigureAwait(false);
        }

        return session;
    }

    public string PathOf(string file) => Path.Combine(Folder, file);

    public string UriOf(string file) => new Uri(PathOf(file)).AbsoluteUri;

    public Task<string> TextAsync(string file, CancellationToken cancellationToken) => File.ReadAllTextAsync(PathOf(file), cancellationToken);

    public Task WriteAsync(string file, string text, CancellationToken cancellationToken) => File.WriteAllTextAsync(PathOf(file), text, cancellationToken);

    public async Task<string> OpenAsync(string file, CancellationToken cancellationToken, string? text = null)
    {
        if (text is not null)
        {
            await WriteAsync(file, text, cancellationToken).ConfigureAwait(false);
        }

        string shown = text ?? await TextAsync(file, cancellationToken).ConfigureAwait(false);
        var document = new JsonObject { ["uri"] = UriOf(file), ["languageId"] = "agni", ["version"] = 1, ["text"] = shown };
        await NotifyAsync("textDocument/didOpen", new JsonObject { ["textDocument"] = document }, cancellationToken).ConfigureAwait(false);
        return shown;
    }

    public Task ChangeAsync(string file, string text, CancellationToken cancellationToken) => NotifyAsync("textDocument/didChange", new JsonObject
    {
        ["textDocument"] = new JsonObject { ["uri"] = UriOf(file), ["version"] = 2 },
        ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
    }, cancellationToken);

    public async Task SaveAsync(string file, string text, CancellationToken cancellationToken)
    {
        await ChangeAsync(file, text, cancellationToken).ConfigureAwait(false);
        await WriteAsync(file, text, cancellationToken).ConfigureAwait(false);
        await NotifyAsync("textDocument/didSave", Document(file), cancellationToken).ConfigureAwait(false);
    }

    public Task CloseAsync(string file, CancellationToken cancellationToken) => NotifyAsync("textDocument/didClose", Document(file), cancellationToken);

    public JsonObject Document(string file) => new() { ["textDocument"] = new JsonObject { ["uri"] = UriOf(file) } };

    public JsonObject At(string file, string text, string marker)
    {
        string plain = marker.Replace("|", string.Empty, StringComparison.Ordinal);
        int found = text.IndexOf(plain, StringComparison.Ordinal);
        Check.True(found >= 0, "The sample has no text '" + plain + "'.");
        int offset = found + Math.Max(0, marker.IndexOf('|', StringComparison.Ordinal));
        JsonObject parameters = Document(file);
        parameters["position"] = new JsonObject
        {
            ["line"] = text.AsSpan(0, offset).Count('\n'),
            ["character"] = offset - (text.LastIndexOf('\n', Math.Max(0, offset - 1), Math.Max(0, offset)) + 1),
        };
        return parameters;
    }

    public async Task<JsonNode?> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        int id = Interlocked.Increment(ref _lastId);
        var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = answer;
        await SendAsync(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters }, cancellationToken).ConfigureAwait(false);
        JsonNode reply = await answer.Task.WaitAsync(Patience, cancellationToken).ConfigureAwait(false);
        return reply["error"] is { } error ? throw new ServerErrorException((int)error["code"]!, (string)error["message"]!) : reply["result"];
    }

    public async Task<string?> RefusalAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        try
        {
            await RequestAsync(method, parameters, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ServerErrorException error)
        {
            return error.Code.ToString(CultureInfo.InvariantCulture) + " " + error.Message;
        }
    }

    public Task NotifyAsync(string method, JsonObject? parameters, CancellationToken cancellationToken) =>
        SendAsync(new JsonObject { ["method"] = method, ["params"] = parameters }, cancellationToken);

    public async Task SendRawAsync(string body, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Stream input = _server.StandardInput.BaseStream;
            await input.WriteAsync(Encoding.ASCII.GetBytes("Content-Length: " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n"), cancellationToken).ConfigureAwait(false);
            await input.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await input.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    public async Task<string[]> HintsAsync(string file, CancellationToken cancellationToken, bool tooltips = false)
    {
        JsonObject parameters = Document(file);
        parameters["range"] = new JsonObject
        {
            ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
            ["end"] = new JsonObject { ["line"] = 9999, ["character"] = 0 },
        };
        JsonNode? hints = await RequestAsync("textDocument/inlayHint", parameters, cancellationToken).ConfigureAwait(false);
        return [.. (hints?.AsArray() ?? []).Select(hint => ((int)hint!["position"]!["line"]! + 1).ToString(CultureInfo.InvariantCulture)
            + " " + (string)hint["label"]! + (tooltips ? " | " + (string?)hint["tooltip"] : string.Empty))];
    }

    public Task WaitForHintsAsync(string file, string[] expected, CancellationToken cancellationToken) =>
        UntilAsync(() => HintsAsync(file, cancellationToken), expected, "verdicts of " + file, cancellationToken);

    public Task WaitForDiagnosticsAsync(string file, string[] expected, CancellationToken cancellationToken) =>
        UntilAsync(() => Task.FromResult(DiagnosticsOf(file)), expected, "mistakes in " + file, cancellationToken);

    public string[] DiagnosticsOf(string file) => _diagnostics.TryGetValue(UriOf(file), out JsonArray? found)
        ? [.. found.Select(static item => ((int)item!["range"]!["start"]!["line"]! + 1).ToString(CultureInfo.InvariantCulture) + " " + (string?)item["code"])] : ["none sent"];

    public string MessagesOf(string file) => _diagnostics.TryGetValue(UriOf(file), out JsonArray? found) ? string.Join('\n', found.Select(static item => (string?)item!["message"])) : string.Empty;

    public async Task<int> StopAsync(CancellationToken cancellationToken)
    {
        await RequestAsync("shutdown", null, cancellationToken).ConfigureAwait(false);
        await NotifyAsync("exit", null, cancellationToken).ConfigureAwait(false);
        await _server.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        return _server.ExitCode;
    }

    public async ValueTask DisposeAsync()
    {
        if (!_server.HasExited)
        {
            _server.Kill(entireProcessTree: true);
            await _server.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        await _reading.ConfigureAwait(false);
        _server.Dispose();
        _writing.Dispose();
        for (int attempt = 0; attempt < 20 && Directory.Exists(Folder); attempt++)
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task UntilAsync(Func<Task<string[]>> read, string[] expected, string what, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        string[] actual = await read().ConfigureAwait(false);
        while (!actual.SequenceEqual(expected, StringComparer.Ordinal) && watch.Elapsed < Patience)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            actual = await read().ConfigureAwait(false);
        }

        Check.SameItems(expected, actual, what);
    }

    private Task SendAsync(JsonObject message, CancellationToken cancellationToken)
    {
        message["jsonrpc"] = "2.0";
        return SendRawAsync(message.ToJsonString(), cancellationToken);
    }

    private async Task ReadAllAsync()
    {
        try
        {
            Stream output = _server.StandardOutput.BaseStream;
            while (await ReadAsync(output).ConfigureAwait(false) is { } message)
            {
                await ReceiveAsync(message).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        foreach (TaskCompletionSource<JsonNode> waiting in _waiting.Values)
        {
            waiting.TrySetException(new InvalidOperationException("The server stopped."));
        }
    }

    private async Task ReceiveAsync(JsonNode message)
    {
        string? method = (string?)message["method"];
        if (method is null)
        {
            if (message["id"] is JsonValue id && id.TryGetValue(out int number) && _waiting.TryRemove(number, out TaskCompletionSource<JsonNode>? waiting))
            {
                waiting.TrySetResult(message);
            }

            return;
        }

        if (method == "textDocument/publishDiagnostics")
        {
            _diagnostics[(string)message["params"]!["uri"]!] = message["params"]!["diagnostics"]!.AsArray();
        }

        if (message["id"] is { } request)
        {
            await SendAsync(new JsonObject { ["id"] = request.DeepClone(), ["result"] = null }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<JsonNode?> ReadAsync(Stream output)
    {
        var header = new StringBuilder();
        byte[] one = new byte[1];
        while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await output.ReadAsync(one).ConfigureAwait(false) == 0)
            {
                return null;
            }

            header.Append((char)one[0]);
        }

        const string name = "Content-Length:";
        string length = header.ToString().Split("\r\n").First(static line => line.StartsWith(name, StringComparison.OrdinalIgnoreCase))[name.Length..];
        byte[] body = new byte[int.Parse(length, CultureInfo.InvariantCulture)];
        await output.ReadExactlyAsync(body).ConfigureAwait(false);
        return JsonNode.Parse(body);
    }
}
