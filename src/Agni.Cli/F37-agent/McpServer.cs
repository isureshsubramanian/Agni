using System.Text.Json;

namespace Agni.Cli;

public static class McpServer
{
    internal const string Name = "mcp";
    internal const string Detail = "Serve Agni tools over standard input and output using the Model Context Protocol.";

    private const string ProtocolVersion = "2025-11-25";

    private sealed record Pending(JsonElement Id, CancellationTokenSource Cancellation, Task Work);

    public static async Task<int> RunAsync(TextReader input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var writes = new SemaphoreSlim(1);
        using var tools = new SemaphoreSlim(1);
        var pending = new List<Pending>();
        bool eof = false;

        async Task SendAsync(object message, CancellationToken token)
        {
            string line = JsonSerializer.Serialize(message);
            await writes.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                await output.WriteAsync((line + "\n").AsMemory(), session.Token).ConfigureAwait(false);
                await output.FlushAsync(session.Token).ConfigureAwait(false);
            }
            finally
            {
                writes.Release();
            }
        }

        async Task CallAsync(JsonElement id, string[] args, CancellationToken token)
        {
            try
            {
                await tools.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    using var commandOutput = new StringWriter();
                    using var commandError = new StringWriter();
                    int code = await AgniCommandLine.RunAsync(args, commandOutput, commandError, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    await SendAsync(Reply(id, new
                    {
                        content = new[] { new { type = "text", text = commandOutput.ToString() } },
                        isError = code != ExitCodes.Success,
                    }), token).ConfigureAwait(false);
                }
                finally
                {
                    tools.Release();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
                await session.CancelAsync().ConfigureAwait(false);
            }
        }

        try
        {
            while (await Task.Run(() => input.ReadLineAsync(session.Token).AsTask(), session.Token)
                .WaitAsync(session.Token).ConfigureAwait(false) is { } line)
            {
                for (int index = pending.Count - 1; index >= 0; index--)
                {
                    Pending completed = pending[index];
                    if (completed.Work.IsCompleted)
                    {
                        await completed.Work.ConfigureAwait(false);
                        completed.Cancellation.Dispose();
                        pending.RemoveAt(index);
                    }
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(line);
                }
                catch (JsonException)
                {
                    await SendAsync(Failure(null, -32700, "Parse error"), session.Token).ConfigureAwait(false);
                    continue;
                }

                using (document)
                {
                    JsonElement message = document.RootElement;
                    JsonElement id = Property(message, "id");
                    JsonElement method = Property(message, "method");
                    JsonElement parameters = Property(message, "params");
                    if (!IsVersion(Property(message, "jsonrpc"), "2.0") || method.ValueKind != JsonValueKind.String
                        || (id.ValueKind != JsonValueKind.Undefined && !IsId(id)))
                    {
                        await SendAsync(Failure(IsId(id) ? id : null, -32600, "Invalid Request"), session.Token).ConfigureAwait(false);
                        continue;
                    }

                    if (id.ValueKind == JsonValueKind.Undefined)
                    {
                        if (method.GetString() == "notifications/cancelled")
                        {
                            JsonElement cancelled = Property(parameters, "requestId");
                            foreach (Pending call in pending.Where(call => IsId(cancelled) && JsonElement.DeepEquals(call.Id, cancelled)))
                            {
                                await call.Cancellation.CancelAsync().ConfigureAwait(false);
                            }
                        }

                        continue;
                    }

                    string problem = "";
                    if (method.GetString() == "tools/call" && McpTools.Arguments(parameters, out problem) is { } args)
                    {
                        JsonElement requestId = id.Clone();
                        var request = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                        pending.Add(new(requestId, request, Task.Run(() => CallAsync(requestId, args, request.Token), CancellationToken.None)));
                        continue;
                    }

                    object response = method.GetString() switch
                    {
                        "initialize" when Property(parameters, "protocolVersion").ValueKind == JsonValueKind.String =>
                            Reply(id, Initialize(Property(parameters, "protocolVersion").GetString())),
                        "initialize" => Failure(id, -32602, "Invalid params: 'protocolVersion' is required and must be a string"),
                        "tools/call" => Failure(id, -32602, "Invalid params: " + problem),
                        "tools/list" => Reply(id, McpTools.List()),
                        "ping" => Reply(id, new { }),
                        _ => Failure(id, -32601, "Method not found"),
                    };
                    await SendAsync(response, session.Token).ConfigureAwait(false);
                }
            }

            eof = true;
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
        }
        catch (IOException exception)
        {
            await error.WriteLineAsync(exception.Message.AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (!eof)
            {
                await session.CancelAsync().ConfigureAwait(false);
            }

            try
            {
                await Task.WhenAll(pending.Select(call => call.Work)).ConfigureAwait(false);
            }
            finally
            {
                foreach (Pending call in pending)
                {
                    call.Cancellation.Dispose();
                }
            }
        }

        return cancellationToken.IsCancellationRequested ? ExitCodes.Cancelled : ExitCodes.Success;
    }

    internal static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement property) ? property : default;

    private static bool IsVersion(JsonElement value, string version) =>
        value.ValueKind == JsonValueKind.String && value.ValueEquals(version);

    private static bool IsId(JsonElement id) => id.ValueKind is JsonValueKind.String or JsonValueKind.Number;

    private static object Initialize(string? version) => new
    {
        protocolVersion = version is "2024-11-05" or "2025-03-26" or "2025-06-18" ? version : ProtocolVersion,
        serverInfo = new { name = "agni", version = AgniCommandLine.Version },
        capabilities = new { tools = new { } },
    };

    private static object Reply(JsonElement id, object result) => new { jsonrpc = "2.0", id, result };

    private static object Failure(JsonElement? id, int code, string message) =>
        new { jsonrpc = "2.0", id, error = new { code, message } };
}
