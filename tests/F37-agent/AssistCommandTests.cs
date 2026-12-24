using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.TestRunner;
using Agni.Tests.AgentKit;
using static Agni.Tests.Agent.AssistKit;

namespace Agni.Tests.Agent;

internal static class AssistCommandTests
{
    private static readonly string[] McpToolNames = ["check", "verify", "test", "explain", "audit", "edit"];

    [Test]
    private static Task Assist_text_json_and_exit_codes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("MCP drains requests at end of input", static async token =>
                {
                    using AssistKit kit = await OpenAsync("mcp-eof", token, DoubleFnWithTypeError).ConfigureAwait(false);
                    string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call",
                        @params = new { name = "check", arguments = new { file = kit.Path } } });
                    using var input = new StringReader(request);
                    using var output = new StringWriter();
                    using var error = new StringWriter();
                    Check.Equal(0, await McpServer.RunAsync(input, output, error, token).ConfigureAwait(false));
                    Check.Contains("\"id\":1", output.ToString().Replace(" ", "", StringComparison.Ordinal));
                    Check.Contains("\"result\"", output.ToString());
                }),
                ("text: a line per round and a final line", Text_output),
                ("json: the same as one object", Json_output),
                ("exit codes: usage errors send nothing, a model program is asked", Exit_codes),
                ("help and AGNI3653 name lemmas and new type rules", Help_and_reply_rules_include_lemmas_and_new_type_rules),
                ("MCP initializes and lists all six tool schemas", McpListsToolsAsync),
                ("MCP check returns the CLI's error JSON", static async rowToken =>
                {
                    using AssistKit kit = await OpenAsync("mcp-check", rowToken, DoubleFnWithTypeError).ConfigureAwait(false);
                    await CompareMcpCallAsync("check", new { file = kit.Path }, ["check", kit.Path], rowToken).ConfigureAwait(false);
                }),
                ("MCP edit returns the CLI's approval lock refusal", static async rowToken =>
                {
                    using AssistKit kit = await OpenAsync("mcp-edit-lock", rowToken).ConfigureAwait(false);
                    await kit.ApproveAsync(rowToken).ConfigureAwait(false);
                    await CompareMcpCallAsync("edit", new { file = kit.Path, edit = "remove-line", fn = "add", line = "ensures result == a + b" },
                        ["edit", kit.Path, "remove-line", "--fn", "add", "--line", "ensures result == a + b"], rowToken).ConfigureAwait(false);
                    await kit.UnchangedAsync(rowToken).ConfigureAwait(false);
                }),
                ("an old proposal agni wrote is removed at the start and another file stops the run", static async rowToken =>
                {
                    using AssistKit kit = await OpenAsync("cli-old-proposal", rowToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(kit.Proposal, "fn earlier() -> Int {\n    return 1\n}\n", rowToken).ConfigureAwait(false);
                    (int code, _, string error) = await kit.CliAsync(new RecordedModelConnection("alpha", DoubleFn), rowToken).ConfigureAwait(false);
                    Check.Equal(0, code, "exit code: " + error);
                    Check.True(!File.Exists(kit.Proposal), "the old proposal is removed");
                    Check.DoesNotContain("Move it away", error);

                    using AssistKit other = await OpenAsync("cli-other-proposal", rowToken).ConfigureAwait(false);
                    await File.WriteAllTextAsync(other.Proposal, "Notes for later: {", rowToken).ConfigureAwait(false);
                    (int otherCode, _, string otherError) = await other.CliAsync(new RecordedModelConnection("alpha", DoubleFn), rowToken).ConfigureAwait(false);
                    Check.Equal(2, otherCode, "exit code: " + otherError);
                    Check.Equal("Notes for later: {", await File.ReadAllTextAsync(other.Proposal, rowToken).ConfigureAwait(false));
                    Check.Contains("shop.agni.assist does not look like a proposal agni assist wrote", otherError);
                }),
            ],
            cancellationToken);

    private static async Task McpListsToolsAsync(CancellationToken cancellationToken)
    {
        const string initialize = """{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""";
        const string initialized = """{"jsonrpc":"2.0","method":"notifications/initialized"}""";
        const string list = """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""";
        using var inputBytes = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', initialize, initialized, list)));
        using var outputBytes = new MemoryStream();
        using var input = new StreamReader(inputBytes, Encoding.UTF8);
        using var output = new StreamWriter(outputBytes, new UTF8Encoding(false), leaveOpen: true);
        using var error = new StringWriter();
        Check.Equal(0, await McpServer.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false));
        Check.Equal(string.Empty, error.ToString());
        string[] lines = Encoding.UTF8.GetString(outputBytes.ToArray()).TrimEnd().Split('\n');
        Check.Equal(2, lines.Length);
        using JsonDocument handshake = JsonDocument.Parse(lines[0]);
        Check.Equal("init", handshake.RootElement.GetProperty("id").GetString());
        JsonElement result = handshake.RootElement.GetProperty("result");
        Check.Equal("2025-11-25", result.GetProperty("protocolVersion").GetString());
        Check.Equal("agni", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Check.Equal(AgniCommandLine.Version, result.GetProperty("serverInfo").GetProperty("version").GetString());
        Check.Equal(JsonValueKind.Object, result.GetProperty("capabilities").GetProperty("tools").ValueKind);
        using JsonDocument listing = JsonDocument.Parse(lines[1]);
        Check.Equal(2, listing.RootElement.GetProperty("id").GetInt32());
        JsonElement.ArrayEnumerator tools = listing.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray();
        Check.SameItems(McpToolNames,
            tools.Select(tool => tool.GetProperty("name").GetString()!).ToArray());
        foreach (JsonElement tool in tools)
        {
            JsonElement schema = tool.GetProperty("inputSchema");
            Check.Equal("object", schema.GetProperty("type").GetString());
            Check.Equal("string", schema.GetProperty("properties").GetProperty("file").GetProperty("type").GetString());
        }
    }

    private static async Task CompareMcpCallAsync(string name, object arguments, string[] cli, CancellationToken cancellationToken)
    {
        using var expected = new StringWriter();
        using var error = new StringWriter();
        Check.Equal(1, await AgniCommandLine.RunAsync([.. cli, "--json"], expected, error, cancellationToken).ConfigureAwait(false));
        if (name == "edit")
        {
            Check.Contains("approval lock refused it", expected.ToString());
        }

        string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name, arguments } });
        using var requests = new AnonymousPipeServerStream(PipeDirection.In);
        using var responses = new AnonymousPipeServerStream(PipeDirection.Out);
        using var send = new AnonymousPipeClientStream(PipeDirection.Out, requests.ClientSafePipeHandle);
        using var receive = new AnonymousPipeClientStream(PipeDirection.In, responses.ClientSafePipeHandle);
        using var input = new StreamReader(requests, Encoding.UTF8, leaveOpen: true);
        using var output = new StreamWriter(responses, new UTF8Encoding(false), leaveOpen: true);
        Task<int> serving = McpServer.RunAsync(input, output, error, cancellationToken);
        try
        {
            using var writer = new StreamWriter(send, new UTF8Encoding(false), leaveOpen: true);
            using var reader = new StreamReader(receive, Encoding.UTF8, leaveOpen: true);
            await writer.WriteLineAsync(request.AsMemory(), cancellationToken).ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument response = JsonDocument.Parse(await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) ?? string.Empty);
            Check.Equal(3, response.RootElement.GetProperty("id").GetInt32());
            JsonElement result = response.RootElement.GetProperty("result");
            Check.True(result.GetProperty("isError").GetBoolean(), "the tool exit code indicates failure");
            JsonElement content = result.GetProperty("content").EnumerateArray().Single();
            Check.Equal("text", content.GetProperty("type").GetString());
            Check.Equal(expected.ToString(), content.GetProperty("text").GetString(), "the full CLI JSON");
        }
        finally
        {
            await send.DisposeAsync().ConfigureAwait(false);
            Check.Equal(0, await serving.ConfigureAwait(false));
        }

        Check.Equal(string.Empty, error.ToString());
    }

    private static async Task Text_output(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("cli-text", cancellationToken).ConfigureAwait(false);
        var model = new RecordedModelConnection("alpha", DoubleFnWithTypeError, DoubleFn);
        (int code, string output, string error) = await kit.CliAsync(model, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, "exit code: " + error);
        string[] lines = output.TrimEnd('\n').Split('\n');
        Check.Equal(3, lines.Length, "two round lines and a final line: " + output);
        Check.Contains("Round 1: added function larger. Check: ", lines[0]);
        Check.Contains("error", lines[0]);
        Check.Contains("Round 2: replaced the body of function larger. Check: no errors. Verify: ", lines[1]);
        Check.Equal($"Done in 2 rounds: wrote {kit.Path}.", lines[2], "final line");
        string skill = await KitFiles.ReadTextAsync(KitFiles.SkillPath, cancellationToken).ConfigureAwait(false);
        Check.Contains(AssistLoop.KitLabel + skill, Sent(model.Requests[0]));
        Check.Contains("fn larger", await kit.ReadAsync(cancellationToken).ConfigureAwait(false));

        using AssistKit locked = await OpenAsync("cli-text-lock", cancellationToken).ConfigureAwait(false);
        await locked.ApproveAsync(cancellationToken).ConfigureAwait(false);
        string weaker = Shop.Replace("ensures result == a + b", "ensures result >= a", StringComparison.Ordinal);
        (int lockCode, string lockOutput, string lockError) = await locked.CliAsync(new RecordedModelConnection("alpha", weaker), cancellationToken).ConfigureAwait(false);
        Check.Equal(1, lockCode, "a lock refusal gives 1");
        Check.Contains("Round 1: changed the promise lines of function add.", lockOutput);
        Check.Contains(DiagnosticCodes.PromiseChangedSinceApproval.Code, lockError);
        Check.Contains(DiagnosticCodes.AssistStoppedByLock.Code + ":", lockError);
        Check.Contains("agni contracts --approve", lockError);
        await locked.UnchangedAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task Help_and_reply_rules_include_lemmas_and_new_type_rules(CancellationToken cancellationToken)
    {
        Check.Contains("lemmas", AssistCommand.Detail);
        Check.Contains("new type declarations with where rules", AssistCommand.Detail);
        Check.Contains("lemmas", DiagnosticCodes.AssistReplyNotPlaced.Explanation);
        Check.Contains("new type declarations with where rules", DiagnosticCodes.AssistReplyNotPlaced.Explanation);

        using AssistKit kit = await OpenAsync("cli-type-rule", cancellationToken).ConfigureAwait(false);
        const string NewTypeAndFn = "type Qty = Int where value >= 1 and value <= 10\n\nfn scale(q: Qty) -> Int\n    ensures result >= 2\n{\n    return q * 2\n}";
        (int code, string output, string error) = await kit.CliAsync(new RecordedModelConnection("alpha", NewTypeAndFn), cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, "new type rule placed: " + error + output);
        Check.Contains("type Qty = Int where value >= 1 and value <= 10", await kit.ReadAsync(cancellationToken).ConfigureAwait(false));
    }

    private static async Task Json_output(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("cli-json", cancellationToken).ConfigureAwait(false);
        (int code, string output, string error) = await kit.CliAsync(new RecordedModelConnection("alpha", DoubleFn), cancellationToken, "--json").ConfigureAwait(false);
        Check.Equal(0, code, "exit code");
        Check.Equal(string.Empty, error, "standard error");
        using (JsonDocument doc = JsonDocument.Parse(output))
        {
            JsonElement root = doc.RootElement;
            Check.Equal("assist", root.GetProperty("command").GetString(), "command");
            Check.True(root.GetProperty("ok").GetBoolean(), "ok");
            Check.Equal("done", root.GetProperty("status").GetString(), "status");
            Check.Equal(0, root.GetProperty("exitCode").GetInt32(), "exitCode");
            Check.True(root.GetProperty("written").GetBoolean(), "written");
            Check.Equal(JsonValueKind.Null, root.GetProperty("proposal").ValueKind, "no proposal");
            JsonElement round = root.GetProperty("rounds").EnumerateArray().Single();
            Check.Equal(1, round.GetProperty("round").GetInt32(), "round number");
            Check.Equal("added function larger", round.GetProperty("changes").EnumerateArray().Single().GetString(), "changes");
            Check.Equal(0, round.GetProperty("checkErrors").GetInt32(), "check errors");
            Check.Contains("proved", round.GetProperty("verify").GetString()!);
        }

        using AssistKit failing = await OpenAsync("cli-json-fail", cancellationToken).ConfigureAwait(false);
        (int failCode, string failOutput, _) = await failing.CliAsync(new RecordedModelConnection("alpha", static _ => string.Empty), cancellationToken, "--json", "--rounds", "1")
            .ConfigureAwait(false);
        Check.Equal(1, failCode, "rounds used up gives 1");
        using JsonDocument failed = JsonDocument.Parse(failOutput);
        Check.Equal("rounds-used-up", failed.RootElement.GetProperty("status").GetString(), "status");
        Check.True(!failed.RootElement.GetProperty("written").GetBoolean(), "not written");
        Check.Contains(DiagnosticCodes.AssistRoundsUsedUp.Code, failed.RootElement.GetProperty("message").GetString()!);
        Check.Contains(DiagnosticCodes.AssistReplyMalformed.Code,
            failed.RootElement.GetProperty("rounds")[0].GetProperty("problems")[0].GetString()!);
        await failing.UnchangedAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task Exit_codes(CancellationToken cancellationToken)
    {
        using AssistKit kit = await OpenAsync("cli-exit", cancellationToken).ConfigureAwait(false);
        string replyFile = await kit.WriteAsync("reply.txt", DoubleFn + "\n", cancellationToken).ConfigureAwait(false);
        string capture = Path.Combine(kit.Folder, "request.json");
        string model = await WriteModelProgramAsync(kit.Folder, replyFile, capture, cancellationToken).ConfigureAwait(false);

        ProcessResult noModel = await RunAgniAsync(kit.Folder, string.Empty, cancellationToken, "assist", "shop.agni", TaskText).ConfigureAwait(false);
        Check.Equal(2, noModel.ExitCode, "no AGNI_MODEL_A is a usage error");
        Check.Contains(DiagnosticCodes.AssistNeedsModel.Code + ":", noModel.Error);
        Check.Contains("AGNI_MODEL_A", noModel.Error);
        Check.True(!File.Exists(capture), "nothing was sent");

        string[][] usage =
        [
            ["assist"],
            ["assist", "shop.agni"],
            ["assist", "shop.agni", TaskText, "--rounds", "9"],
            ["assist", "missing.agni", TaskText],
            ["assist", "shop.agni", TaskText, "extra"],
        ];
        foreach (string[] line in usage)
        {
            ProcessResult refused = await RunAgniAsync(kit.Folder, model, cancellationToken, line).ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, string.Join(' ', line) + " exit code");
            Check.DoesNotContain("not built yet", refused.Error);
        }

        Check.True(!File.Exists(capture), "no usage error sent anything");
        Check.Equal(KitFiles.SkillPath, KitLocation.FindSkill(AppContext.BaseDirectory), "the kit is found above agni");
        Check.Equal<string?>(null, KitLocation.FindSkill(kit.Folder), "no kit above a folder without one");
        await kit.UnchangedAsync(cancellationToken).ConfigureAwait(false);

        ProcessResult done = await RunAgniAsync(kit.Folder, model, cancellationToken, "assist", "shop.agni", TaskText).ConfigureAwait(false);
        Check.Equal(0, done.ExitCode, "done gives 0: " + done.Error);
        Check.Contains("Done in 1 round: wrote shop.agni.", done.Output);
        Check.Contains("fn larger", await kit.ReadAsync(cancellationToken).ConfigureAwait(false));
        using JsonDocument request = JsonDocument.Parse(await File.ReadAllTextAsync(capture, cancellationToken).ConfigureAwait(false));
        Check.Equal(AssistLoop.Purpose, request.RootElement.GetProperty("purpose").GetString(), "the model program got the request on standard input");
        Check.Contains(AssistLoop.TaskLabel + TaskText, request.RootElement.GetProperty("texts")[0].GetString()!);
    }

    private static Task<ProcessResult> RunAgniAsync(string folder, string model, CancellationToken cancellationToken, params string[] arguments)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [ModelConnections.ModelAVariable] = model,
            [ModelConnections.ModelBVariable] = string.Empty,
        };
        return ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Tooling.Agni.Program, .. arguments], folder, environment, cancellationToken);
    }

    private static async Task<string> WriteModelProgramAsync(string folder, string replyFile, string capture, CancellationToken cancellationToken)
    {
        var utf8 = new UTF8Encoding(false);
        if (OperatingSystem.IsWindows())
        {
            string script = Path.Combine(folder, "model.cmd");
            string content = "@echo off\r\nfindstr \"^\" > \"" + capture + "\"\r\ntype \"" + replyFile + "\"\r\n";
            await File.WriteAllTextAsync(script, content, utf8, cancellationToken).ConfigureAwait(false);
            return script;
        }

        string path = Path.Combine(folder, "model.sh");
        await File.WriteAllTextAsync(path, "#!/bin/sh\ncat > \"" + capture + "\"\ncat \"" + replyFile + "\"\n", utf8, cancellationToken).ConfigureAwait(false);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
