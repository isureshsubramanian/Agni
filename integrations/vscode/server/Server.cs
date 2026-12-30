using System.Collections.Concurrent;
using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Semantics;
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

    private const int MostProofs = 2;

    private static readonly TimeSpan TypingPause = TimeSpan.FromMilliseconds(200);

    private static readonly TimeSpan ProofPause = TimeSpan.FromMilliseconds(700);

    private static readonly string[] CompletionTriggers = [".", "\""];

    private static readonly string[] FixKinds = ["quickfix"];

    private readonly Workspace _workspace = new();

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _requests = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _publishing = new(Places.Paths);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _proving = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Finding>> _saved = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Verdict>> _verdicts = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlyList<Finding>> _shown = new(Places.Paths);

    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _uses = new(Places.Paths);

    private readonly Dictionary<string, Dictionary<string, IReadOnlyList<Finding>>> _elsewhere = new(Places.Paths);

    private readonly Dictionary<string, SourceFile> _elsewhereFiles = new(Places.Paths);

    private readonly Dictionary<string, long> _versions = new(Places.Paths);

    private readonly Dictionary<string, long> _fullyVerified = new(Places.Paths);

    private readonly System.Threading.Lock _verdictGate = new();

    private readonly SemaphoreSlim _proofGate = new(MostProofs, MostProofs);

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
                return await StopAsync().ConfigureAwait(false);
            }

            using (message)
            {
                JsonElement root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object || JsonText.Of(root, "method") is not { } method)
                {
                    continue;
                }

                JsonElement parameters = root.TryGetProperty("params", out JsonElement given) ? given.Clone() : default;
                if (method == "exit")
                {
                    return await StopAsync().ConfigureAwait(false);
                }

                if (root.TryGetProperty("id", out JsonElement id))
                {
                    await StartRequestAsync(id.Clone(), method, parameters, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ReceiveAsync(method, parameters).ConfigureAwait(false);
                }
            }
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _proofGate.Dispose();
        _publishGate.Dispose();
    }

    private async Task<int> StopAsync()
    {
        await _session.CancelAsync().ConfigureAwait(false);
        AgniCommand.StopAll();
        return _shutdown ? 0 : 1;
    }

    private async Task ReceiveAsync(string method, JsonElement parameters)
    {
        try
        {
            Notified(method, parameters);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await Console.Error.WriteLineAsync((method + ": " + exception.GetType().Name + ": " + exception.Message).AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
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
        _ = method == "agni/verify"
            ? AnswerAsync(id, key, method, parameters, stop)
            : Task.Run(() => AnswerAsync(id, key, method, parameters, stop), CancellationToken.None);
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
            renameProvider = new { prepareProvider = true },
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
            or "textDocument/formatting" or "textDocument/inlayHint" or "textDocument/codeAction" or "textDocument/codeLens" or "textDocument/completion"
            or "textDocument/prepareRename" or "textDocument/rename" or "agni/verify"))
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
            "textDocument/prepareRename" => Rename.Start(analysis, OffsetOf(document, parameters)),
            "textDocument/rename" => await Rename.ApplyAsync(_workspace, analysis, OffsetOf(document, parameters),
                JsonText.Of(parameters, "newName") ?? throw new BadRequestException("The request has no new name."), cancellationToken).ConfigureAwait(false),
            "textDocument/documentSymbol" => Features.Outline(index),
            "textDocument/codeLens" => Features.Lenses(analysis, index, document.Uri),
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
        long version = VersionOf(document.Path);
        await Task.Yield();
        FullResult result = await Verdicts.FullAsync(document, cancellationToken).ConfigureAwait(false);
        if (!TryStore(document, version, result.Verdicts, result.Findings, full: true))
        {
            return new { summary = "A file changed while this was being verified. Verify it again.", ok = false, allProved = false, errors = 0, broken = 0 };
        }

        await PublishAsync(document, cancellationToken).ConfigureAwait(false);
        await RefreshHintsAsync(cancellationToken).ConfigureAwait(false);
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

        if (method == "workspace/didChangeWatchedFiles")
        {
            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("changes", out JsonElement files) && files.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement file in files.EnumerateArray())
                {
                    if (JsonText.Of(file, "uri") is { } changed && Places.PathOf(changed) is { } place)
                    {
                        ChangedOnDisk(place);
                    }
                }
            }

            return;
        }

        if (!method.StartsWith("textDocument/", StringComparison.Ordinal) || UriOf(parameters) is not { } uri || Places.PathOf(uri) is not { } path)
        {
            return;
        }

        switch (method)
        {
            case "textDocument/didOpen" when JsonText.Of(parameters.GetProperty("textDocument"), "text") is { } text:
                Prove(_workspace.Set(uri, path, text), TypingPause);
                Republish(Affected(path));
                break;
            case "textDocument/didChange" when parameters.TryGetProperty("contentChanges", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array
                && changes.GetArrayLength() > 0 && JsonText.Of(changes[changes.GetArrayLength() - 1], "text") is { } text:
                _workspace.Set(uri, path, text);
                Outdated(path);
                break;
            case "textDocument/didSave":
                _workspace.Forget();
                IReadOnlyList<OpenDocument> affected = Affected(path);
                foreach (OpenDocument document in affected.OrderBy(document => Places.Same(document.Path, path) ? 0 : 1))
                {
                    Renew(document.Path);
                    Prove(document, TypingPause);
                }

                Republish(affected);
                break;
            case "textDocument/didClose":
                Close(uri, path);
                break;
        }
    }

    private IReadOnlyList<OpenDocument> Affected(string path) => [.. _workspace.InFolderOf(path)
        .Where(document => Places.Same(document.Path, path) || !_uses.TryGetValue(document.Path, out IReadOnlySet<string>? uses) || uses.Contains(path))];

    private long VersionOf(string path)
    {
        lock (_verdictGate)
        {
            return _versions.GetValueOrDefault(path);
        }
    }

    private bool TryStore(OpenDocument document, long version, IReadOnlyList<Verdict> verdicts, IReadOnlyList<Finding> findings, bool full)
    {
        lock (_verdictGate)
        {
            if (_versions.GetValueOrDefault(document.Path) != version || !ReferenceEquals(_workspace.Find(document.Path), document))
            {
                return false;
            }

            if (full)
            {
                _fullyVerified[document.Path] = version;
            }
            else if (_fullyVerified.TryGetValue(document.Path, out long verified) && verified == version)
            {
                return false;
            }

            _verdicts[document.Path] = verdicts;
            _saved[document.Path] = findings;
            return true;
        }
    }

    private bool Discard(string path)
    {
        lock (_verdictGate)
        {
            _versions[path] = _versions.GetValueOrDefault(path) + 1;
            _saved.TryRemove(path, out _);
            return _verdicts.TryRemove(path, out _);
        }
    }

    private void Renew(string path)
    {
        lock (_verdictGate)
        {
            _versions[path] = _versions.GetValueOrDefault(path) + 1;
        }
    }

    private void Outdated(string path)
    {
        IReadOnlyList<OpenDocument> affected = Affected(path);
        bool others = false;
        foreach (OpenDocument document in affected)
        {
            Cancel(_proving, document.Path);
            bool removed = Discard(document.Path);
            others |= removed && !Places.Same(document.Path, path);
            Prove(document, ProofPause);
        }

        Republish(affected);
        if (others)
        {
            InBackground(RefreshHintsAsync, CancellationTokenSource.CreateLinkedTokenSource(_session.Token));
        }
    }

    private void ChangedOnDisk(string path)
    {
        string name = Path.GetFileName(path);
        if (string.Equals(name, ProjectFileReader.FileName, StringComparison.OrdinalIgnoreCase) || ProjectLibrary.All.Any(library => string.Equals(name, library.SavedName, StringComparison.OrdinalIgnoreCase)))
        {
            _workspace.Forget();
            string folder = Path.GetDirectoryName(path) + Path.DirectorySeparatorChar;
            OpenDocument[] affected = [.. _workspace.Documents.Where(document => document.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))];
            foreach (OpenDocument document in affected)
            {
                Discard(document.Path);
                Prove(document, ProofPause);
            }

            Republish(affected);
        }
        else if (Path.GetFileNameWithoutExtension(path).Length > 0 && _workspace.Find(path) is null)
        {
            _workspace.Forget();
            Outdated(path);
        }
    }

    private void Close(string uri, string path)
    {
        Cancel(_proving, path);
        Cancel(_publishing, path);
        Discard(path);
        _shown.TryRemove(path, out _);
        _workspace.Close(path);
        _uses.TryRemove(path, out _);
        InBackground(async token =>
        {
            await _publishGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_workspace.Find(path) is null)
                {
                    _elsewhere.Remove(path, out Dictionary<string, IReadOnlyList<Finding>>? before);
                    await SendElsewhereAsync(path, uri, token).ConfigureAwait(false);
                    foreach (string other in before?.Keys ?? Enumerable.Empty<string>())
                    {
                        await SendElsewhereAsync(other, Places.UriOf(other), token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                _publishGate.Release();
            }
        }, CancellationTokenSource.CreateLinkedTokenSource(_session.Token));
        IReadOnlyList<OpenDocument> affected = Affected(path);
        foreach (OpenDocument document in affected.Where(document => !_verdicts.ContainsKey(document.Path)))
        {
            Renew(document.Path);
            Prove(document, TypingPause);
        }

        Republish(affected);
    }

    private void Republish(IReadOnlyList<OpenDocument> documents)
    {
        foreach (OpenDocument document in documents)
        {
            InBackground(async stop =>
            {
                await Task.Delay(TypingPause, stop).ConfigureAwait(false);
                await PublishAsync(document, stop).ConfigureAwait(false);
            }, Restart(_publishing, document.Path));
        }
    }

    private void Prove(OpenDocument document, TimeSpan pause) => InBackground(async stop =>
    {
        await Task.Delay(pause, stop).ConfigureAwait(false);
        long version = VersionOf(document.Path);
        if (!await Workspace.IsSavedAsync(document, stop).ConfigureAwait(false))
        {
            return;
        }

        Analysis analysis = await _workspace.AnalyseAsync(document, stop).ConfigureAwait(false);
        foreach (string used in analysis.Uses())
        {
            if (_workspace.Find(used) is { } open && !await Workspace.IsSavedAsync(open, stop).ConfigureAwait(false))
            {
                return;
            }
        }

        IReadOnlyList<Finding> findings;
        IReadOnlyList<Verdict> verdicts;
        await _proofGate.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            findings = analysis.Problem is null ? await Verdicts.CheckAsync(document, stop).ConfigureAwait(false) : [];
            verdicts = await Verdicts.QuickAsync(analysis, stop).ConfigureAwait(false);
        }
        finally
        {
            _proofGate.Release();
        }

        stop.ThrowIfCancellationRequested();
        if (!TryStore(document, version, verdicts, findings, full: false))
        {
            return;
        }

        await PublishAsync(document, stop).ConfigureAwait(false);
        await RefreshHintsAsync(stop).ConfigureAwait(false);
    }, Restart(_proving, document.Path));

    private Task RefreshHintsAsync(CancellationToken cancellationToken) => connection.RequestAsync("workspace/inlayHint/refresh", cancellationToken);

    private async Task PublishAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        Analysis analysis = await _workspace.AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
        if (ReferenceEquals(_workspace.Find(document.Path), document))
        {
            _uses[document.Path] = analysis.Uses();
        }

        var findings = new List<Finding>();
        if (analysis.Problem is { } problem)
        {
            findings.Add(new Finding(document.Path, new TextSpan(0, 0), null, Severity.Error, problem, []));
        }

        if (analysis.Program is { } program)
        {
            findings.AddRange((analysis.UsesPackages ? program.Files.Values.SelectMany(static file => file.Tree.Diagnostics) : program.AllDiagnostics).Select(Finding.From));
        }

        if (analysis.Problem is null)
        {
            var known = findings.Select(static finding => (finding.Path, finding.Code, finding.Span.Start)).ToHashSet();
            findings.AddRange((_saved.GetValueOrDefault(document.Path) ?? []).Where(finding => known.Add((finding.Path, finding.Code, finding.Span.Start)) || finding.Code is null));
        }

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
            Dictionary<string, IReadOnlyList<Finding>> before = _elsewhere.GetValueOrDefault(document.Path) ?? [];
            var now = new Dictionary<string, IReadOnlyList<Finding>>(Places.Paths);
            foreach (IGrouping<string, Finding> group in findings.Where(finding => !Places.Same(finding.Path, document.Path)).GroupBy(static finding => finding.Path, Places.Paths))
            {
                if (Path.IsPathFullyQualified(group.Key) && analysis.Program?.Files.Values.FirstOrDefault(file => Places.Same(file.Tree.File.Path, group.Key)) is { } file)
                {
                    now.Add(group.Key, [.. group]);
                    _elsewhereFiles[group.Key] = file.Tree.File;
                }
            }

            _elsewhere[document.Path] = now;
            foreach (string path in before.Keys.Union(now.Keys, Places.Paths).Where(path => _workspace.Find(path) is null))
            {
                await SendElsewhereAsync(path, Places.UriOf(path), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private Task SendElsewhereAsync(string path, string uri, CancellationToken cancellationToken)
    {
        SourceFile file = _elsewhereFiles.GetValueOrDefault(path) ?? new SourceFile(path, string.Empty);
        Finding[] all = [.. _elsewhere.Values.SelectMany(found => found.GetValueOrDefault(path) ?? [])
            .Where(finding => finding.Span.End <= file.Text.Length)
            .DistinctBy(static finding => (finding.Code, finding.Span, finding.Message))];
        return SendAsync(uri, all, file, cancellationToken);
    }

    private Task SendAsync(string uri, IReadOnlyList<Finding> findings, SourceFile file, CancellationToken cancellationToken) =>
        connection.NotifyAsync("textDocument/publishDiagnostics", new { uri, diagnostics = findings.Select(finding => finding.ToMessage(file)).ToArray() }, cancellationToken);

    private static void InBackground(Func<CancellationToken, Task> work, CancellationTokenSource stop) => _ = Task.Run(async () =>
    {
        try
        {
            await work(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync((exception.GetType().Name + ": " + exception.Message).AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            stop.Dispose();
        }
    }, CancellationToken.None);

    private CancellationTokenSource Restart(ConcurrentDictionary<string, CancellationTokenSource> jobs, string path)
    {
        Cancel(jobs, path);
        var next = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        jobs[path] = next;
        return next;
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
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("textDocument", out JsonElement document) ? JsonText.Of(document, "uri") : null;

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

}

internal sealed class BadRequestException(string message) : Exception(message);
