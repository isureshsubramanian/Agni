using System.Collections.Concurrent;
using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed class Server(Connection connection) : IDisposable
{
    private const int ParseError = -32700;

    private const int InvalidRequest = -32600;

    private const int MethodNotFound = -32601;

    private const int InvalidParams = -32602;

    private const int InternalError = -32603;

    private const int RequestCancelled = -32800;

    private const int NotReady = -32002;

    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(200);

    private static readonly string[] CompletionTriggers = ["."];

    private static readonly string[] FixKinds = ["quickfix"];

    private readonly Workspace _workspace = new();

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _requests = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _publishing = new(Places.Paths);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _proving = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Finding>> _saved = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Verdict>> _verdicts = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Finding>> _shown = new(Places.Paths);

    private readonly Dictionary<string, HashSet<string>> _elsewhere = new(Places.Paths);

    private readonly SemaphoreSlim _publishGate = new(1, 1);

    private readonly CancellationTokenSource _session = new();

    private bool _ready;

    private bool _shutdown;

    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration stopped = cancellationToken.Register(_session.Cancel);
        while (true)
        {
            JsonDocument? message;
            try
            {
                message = await connection.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                using JsonDocument none = JsonDocument.Parse("null");
                await connection.FailAsync(none.RootElement, ParseError, "The message is not JSON.", cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                await Console.Error.WriteLineAsync(exception.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
                message = null;
            }

            if (message is null)
            {
                await _session.CancelAsync().ConfigureAwait(false);
                return _shutdown ? 0 : 1;
            }

            using (message)
            {
                JsonElement root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Text(root, "method") is not { } method)
                {
                    continue;
                }

                JsonElement parameters = root.TryGetProperty("params", out JsonElement given) ? given.Clone() : default;
                if (method == "exit")
                {
                    await _session.CancelAsync().ConfigureAwait(false);
                    return _shutdown ? 0 : 1;
                }

                if (root.TryGetProperty("id", out JsonElement id))
                {
                    await StartRequestAsync(id.Clone(), method, parameters, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    Notified(method, parameters);
                }
            }
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _publishGate.Dispose();
    }

    private async Task StartRequestAsync(JsonElement id, string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (method == "initialize")
        {
            _ready = true;
            await connection.ReplyAsync(id, Capabilities(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!_ready)
        {
            await connection.FailAsync(id, NotReady, "The first request is 'initialize'.", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_shutdown)
        {
            await connection.FailAsync(id, InvalidRequest, "The server is shutting down.", cancellationToken).ConfigureAwait(false);
            return;
        }

        if (method == "shutdown")
        {
            _shutdown = true;
            await connection.ReplyAsync(id, null, cancellationToken).ConfigureAwait(false);
            return;
        }

        var stop = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        string key = id.GetRawText();
        _requests[key] = stop;
        _ = Task.Run(() => AnswerAsync(id, key, method, parameters, stop), CancellationToken.None);
    }

    private async Task AnswerAsync(JsonElement id, string key, string method, JsonElement parameters, CancellationTokenSource stop)
    {
        try
        {
            object? result = await HandleAsync(method, parameters, stop.Token).ConfigureAwait(false);
            await connection.ReplyAsync(id, result, _session.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_session.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            (int code, string text) = exception switch
            {
                OperationCanceledException => (RequestCancelled, "The request was cancelled."),
                NotSupportedException => (MethodNotFound, exception.Message),
                BadRequestException => (InvalidParams, exception.Message),
                _ => (InternalError, exception.GetType().Name + ": " + exception.Message),
            };
            await ReportFailureAsync(id, code, text).ConfigureAwait(false);
        }
        finally
        {
            _requests.TryRemove(key, out _);
            stop.Dispose();
        }
    }

    private async Task ReportFailureAsync(JsonElement id, int code, string text)
    {
        try
        {
            await connection.FailAsync(id, code, text, _session.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private static object Capabilities() => new
    {
        capabilities = new
        {
            positionEncoding = "utf-16",
            textDocumentSync = new { openClose = true, change = 1, save = new { includeText = false } },
            hoverProvider = true,
            definitionProvider = true,
            referencesProvider = true,
            documentSymbolProvider = true,
            documentFormattingProvider = true,
            inlayHintProvider = true,
            codeActionProvider = new { codeActionKinds = FixKinds },
            codeLensProvider = new { resolveProvider = false },
            completionProvider = new { triggerCharacters = CompletionTriggers, resolveProvider = false },
        },
        serverInfo = new { name = "agni", version = AgniCommandLine.Version },
    };

    private async Task<object?> HandleAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (method is not ("textDocument/hover" or "textDocument/definition" or "textDocument/references" or "textDocument/documentSymbol"
            or "textDocument/formatting" or "textDocument/inlayHint" or "textDocument/codeAction" or "textDocument/codeLens" or "textDocument/completion" or "agni/verify"))
        {
            throw new NotSupportedException($"The method '{method}' is not supported.");
        }

        if (DocumentOf(parameters) is not { } document)
        {
            return null;
        }

        if (method == "textDocument/formatting")
        {
            return await FormatAsync(document, cancellationToken).ConfigureAwait(false);
        }

        if (method == "agni/verify")
        {
            return await VerifyAsync(document, cancellationToken).ConfigureAwait(false);
        }

        if (method == "textDocument/completion")
        {
            return await Completion.AtAsync(_workspace, document, OffsetOf(document, parameters), cancellationToken).ConfigureAwait(false);
        }

        if (method == "textDocument/codeAction")
        {
            return Features.Fixes(_workspace, _shown.GetValueOrDefault(document.Path) ?? [], document.File, SpanOf(document, parameters));
        }

        Analysis analysis = await _workspace.AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
        if (analysis.Entry is not { } index)
        {
            return null;
        }

        return method switch
        {
            "textDocument/hover" => Features.Hover(index, OffsetOf(document, parameters)),
            "textDocument/definition" => Features.Definition(_workspace, index, OffsetOf(document, parameters)),
            "textDocument/references" => await Features.ReferencesAsync(_workspace, analysis, OffsetOf(document, parameters),
                parameters.TryGetProperty("context", out JsonElement context) && context.TryGetProperty("includeDeclaration", out JsonElement include) && include.ValueKind == JsonValueKind.True,
                cancellationToken).ConfigureAwait(false),
            "textDocument/documentSymbol" => Features.Outline(index),
            "textDocument/codeLens" => Features.Lenses(index, document.Uri),
            _ => Verdicts.Hints(_verdicts.GetValueOrDefault(document.Path) ?? [], index, SpanOf(document, parameters)),
        };
    }

    private static async Task<object?> FormatAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        string text = document.File.Text;
        FormatResult result = await DeepWork.RunAsync(() => Formatter.FormatText(text, document.Path), cancellationToken).ConfigureAwait(false);
        return result.Reason is not null || result.Text == text ? Array.Empty<object>()
            : new[] { new { range = Places.Of(document.File, document.File.FullSpan), newText = result.Text } };
    }

    private async Task<object?> VerifyAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        FullResult result = await Verdicts.FullAsync(document, cancellationToken).ConfigureAwait(false);
        if (ReferenceEquals(_workspace.Find(document.Path), document))
        {
            Cancel(_proving, document.Path);
            _verdicts[document.Path] = result.Verdicts;
            _saved[document.Path] = result.Findings;
            await PublishAsync(document, cancellationToken).ConfigureAwait(false);
            await RefreshHintsAsync(cancellationToken).ConfigureAwait(false);
        }

        return new
        {
            summary = result.Summary,
            ok = result.Ok,
            allProved = result.AllProved,
            errors = result.Findings.Count(static finding => finding.Severity == Severity.Error),
            broken = result.Verdicts.Count(static verdict => verdict.Word == Verdict.Broken),
        };
    }

    private void Notified(string method, JsonElement parameters)
    {
        if (method == "$/cancelRequest")
        {
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("id", out JsonElement id)
                && _requests.TryGetValue(id.GetRawText(), out CancellationTokenSource? request))
            {
                CancelQuietly(request);
            }

            return;
        }

        if (!method.StartsWith("textDocument/", StringComparison.Ordinal) || UriOf(parameters) is not { } uri || Places.PathOf(uri) is not { } path)
        {
            return;
        }

        switch (method)
        {
            case "textDocument/didOpen" when Text(parameters.GetProperty("textDocument"), "text") is { } text:
                Prove(_workspace.Set(uri, path, text));
                RepublishFolder(path);
                break;
            case "textDocument/didChange" when parameters.TryGetProperty("contentChanges", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array
                && changes.GetArrayLength() > 0 && Text(changes[changes.GetArrayLength() - 1], "text") is { } text:
                _workspace.Set(uri, path, text);
                foreach (OpenDocument document in _workspace.InFolderOf(path))
                {
                    Cancel(_proving, document.Path);
                    _verdicts.TryRemove(document.Path, out _);
                    _saved.TryRemove(document.Path, out _);
                }

                RepublishFolder(path);
                break;
            case "textDocument/didSave":
                _workspace.Forget();
                foreach (OpenDocument document in _workspace.InFolderOf(path))
                {
                    Prove(document);
                }

                RepublishFolder(path);
                break;
            case "textDocument/didClose":
                Close(uri, path);
                break;
        }
    }

    private void Close(string uri, string path)
    {
        Cancel(_proving, path);
        Cancel(_publishing, path);
        _verdicts.TryRemove(path, out _);
        _saved.TryRemove(path, out _);
        _shown.TryRemove(path, out _);
        _workspace.Close(path);
        InBackground(async token =>
        {
            await _publishGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await SendAsync(uri, [], new SourceFile(path, string.Empty), token).ConfigureAwait(false);
                if (_elsewhere.Remove(path, out HashSet<string>? others))
                {
                    foreach (string other in others.Where(other => _workspace.Find(other) is null))
                    {
                        await SendAsync(Places.UriOf(other), [], new SourceFile(other, string.Empty), token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _publishGate.Release();
            }
        }, _session.Token);
        RepublishFolder(path);
    }

    private void RepublishFolder(string path)
    {
        foreach (OpenDocument document in _workspace.InFolderOf(path))
        {
            CancellationToken token = Restart(_publishing, document.Path);
            InBackground(async stop =>
            {
                await Task.Delay(TypingPause, stop).ConfigureAwait(false);
                await PublishAsync(document, stop).ConfigureAwait(false);
            }, token);
        }
    }

    private void Prove(OpenDocument document)
    {
        CancellationToken token = Restart(_proving, document.Path);
        InBackground(async stop =>
        {
            await Task.Delay(TypingPause, stop).ConfigureAwait(false);
            string saved = File.Exists(document.Path) ? await File.ReadAllTextAsync(document.Path, stop).ConfigureAwait(false) : string.Empty;
            if (saved != document.File.Text)
            {
                return;
            }

            IReadOnlyList<Finding> findings = await Verdicts.CheckAsync(document, stop).ConfigureAwait(false);
            Analysis analysis = await _workspace.AnalyseAsync(document, stop).ConfigureAwait(false);
            IReadOnlyList<Verdict> verdicts = await Verdicts.QuickAsync(analysis, stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            _saved[document.Path] = findings;
            _verdicts[document.Path] = verdicts;
            await PublishAsync(document, stop).ConfigureAwait(false);
            await RefreshHintsAsync(stop).ConfigureAwait(false);
        }, token);
    }

    private Task RefreshHintsAsync(CancellationToken cancellationToken) => connection.RequestAsync("workspace/inlayHint/refresh", cancellationToken);

    private async Task PublishAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        Analysis analysis = await _workspace.AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
        var findings = new List<Finding>();
        if (analysis.Problem is { } problem)
        {
            findings.Add(new Finding(document.Path, new TextSpan(0, 0), null, Severity.Error, problem, []));
        }

        if (analysis.Program is { } program)
        {
            findings.AddRange((analysis.UsesPackages ? program.Files.Values.SelectMany(static file => file.Tree.Diagnostics) : program.AllDiagnostics).Select(Finding.From));
        }

        var known = findings.Select(static finding => (finding.Path, finding.Code, finding.Span.Start)).ToHashSet();
        findings.AddRange((_saved.GetValueOrDefault(document.Path) ?? []).Where(finding => known.Add((finding.Path, finding.Code, finding.Span.Start)) || finding.Code is null));
        if (analysis.Entry is { } index)
        {
            findings.AddRange(Verdicts.BrokenIn(_verdicts.GetValueOrDefault(document.Path) ?? [], index));
        }

        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_workspace.Find(document.Path), document))
            {
                return;
            }

            Finding[] own = [.. findings.Where(finding => Places.Same(finding.Path, document.Path))];
            _shown[document.Path] = own;
            await SendAsync(document.Uri, own, document.File, cancellationToken).ConfigureAwait(false);
            HashSet<string> before = _elsewhere.GetValueOrDefault(document.Path) ?? new(Places.Paths);
            var now = new HashSet<string>(Places.Paths);
            foreach (IGrouping<string, Finding> group in findings.Where(static finding => Path.IsPathFullyQualified(finding.Path)).GroupBy(static finding => finding.Path, Places.Paths))
            {
                if (_workspace.Find(group.Key) is null && analysis.Program?.Files.Values.FirstOrDefault(file => Places.Same(file.Tree.File.Path, group.Key)) is { } file)
                {
                    now.Add(group.Key);
                    await SendAsync(Places.UriOf(group.Key), [.. group], file.Tree.File, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (string gone in before.Where(path => !now.Contains(path) && _workspace.Find(path) is null))
            {
                await SendAsync(Places.UriOf(gone), [], document.File, cancellationToken).ConfigureAwait(false);
            }

            _elsewhere[document.Path] = now;
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private Task SendAsync(string uri, IReadOnlyList<Finding> findings, SourceFile file, CancellationToken cancellationToken) =>
        connection.NotifyAsync("textDocument/publishDiagnostics", new { uri, diagnostics = findings.Select(finding => finding.ToMessage(file)).ToArray() }, cancellationToken);

    private static void InBackground(Func<CancellationToken, Task> work, CancellationToken cancellationToken) => _ = Task.Run(async () =>
    {
        try
        {
            await work(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync((exception.GetType().Name + ": " + exception.Message).AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }, CancellationToken.None);

    private CancellationToken Restart(ConcurrentDictionary<string, CancellationTokenSource> jobs, string path)
    {
        Cancel(jobs, path);
        var next = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        jobs[path] = next;
        return next.Token;
    }

    private static void Cancel(ConcurrentDictionary<string, CancellationTokenSource> jobs, string path)
    {
        if (jobs.TryRemove(path, out CancellationTokenSource? running))
        {
            CancelQuietly(running);
        }
    }

    private static void CancelQuietly(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private OpenDocument? DocumentOf(JsonElement parameters) =>
        UriOf(parameters) is not { } uri ? throw new BadRequestException("The request names no document.")
            : Places.PathOf(uri) is { } path ? _workspace.Find(path) : null;

    private static string? UriOf(JsonElement parameters) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("textDocument", out JsonElement document) ? Text(document, "uri") : null;

    private static int OffsetOf(OpenDocument document, JsonElement parameters) =>
        parameters.TryGetProperty("position", out JsonElement position) ? Places.Offset(document.File, PositionOf(position))
            : throw new BadRequestException("The request has no position.");

    private static TextSpan SpanOf(OpenDocument document, JsonElement parameters)
    {
        if (!parameters.TryGetProperty("range", out JsonElement range) || !range.TryGetProperty("start", out JsonElement start) || !range.TryGetProperty("end", out JsonElement end))
        {
            throw new BadRequestException("The request has no range.");
        }

        int from = Places.Offset(document.File, PositionOf(start));
        return TextSpan.FromBounds(from, Math.Max(from, Places.Offset(document.File, PositionOf(end))));
    }

    private static Position PositionOf(JsonElement position) =>
        position.TryGetProperty("line", out JsonElement line) && line.TryGetInt32(out int row)
        && position.TryGetProperty("character", out JsonElement character) && character.TryGetInt32(out int column)
            ? new Position(row, column) : throw new BadRequestException("A position needs a line and a character.");

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

internal sealed class BadRequestException(string message) : Exception(message);
