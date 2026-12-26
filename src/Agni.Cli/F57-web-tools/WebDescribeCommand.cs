using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Diagnostics;

namespace Agni.Cli;

internal static class WebDescribeCommand
{
    private const string Command = "web describe";

    private const string LoginRule = "sign-in: people sign in at the addresses below /account, which the framework answers and this file leaves out; while an account is being guessed at, a new browser first solves a puzzle there, with GET /account/puzzle.js";

    private const long LargestOldFile = 64 * 1024 * 1024;

    public static string DefaultPath(string program) => Path.ChangeExtension(program, ".openapi.json");

    public static async Task<int> RunAsync(string path, WebFacts facts, bool hasLogin, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(input);
        string destination = input.Options.GetValueOrDefault(WebCommand.OutOption) ?? DefaultPath(path);
        if (await ProtectedOutput.ProblemAsync(path, destination, stop).ConfigureAwait(false) is { } refused)
        {
            return await WebCommand.FailAsync(Command, path, [refused], input.Json, output, error, stop).ConfigureAwait(false);
        }

        JsonNode? older = null;
        if (input.Options.GetValueOrDefault(WebCommand.CompareOption) is { } compared)
        {
            try
            {
                if (new FileInfo(compared) is { Exists: true, Length: > LargestOldFile })
                {
                    return await WebCommand.FailAsync(Command, path, ["The file '" + ShownPaths.Slashes(compared) + "' is larger than 64 MB."], input.Json, output, error, stop).ConfigureAwait(false);
                }

                older = JsonNode.Parse(await File.ReadAllTextAsync(compared, stop).ConfigureAwait(false), documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return await WebCommand.FailAsync(Command, path, ["The file '" + ShownPaths.Slashes(compared) + "' cannot be read as JSON."], input.Json, output, error, stop).ConfigureAwait(false);
            }

            if (OpenApiCompare.Problem(older) is { } problem)
            {
                return await WebCommand.FailAsync(Command, path, ["The file '" + ShownPaths.Slashes(compared) + "': " + problem + "."], input.Json, output, error, stop).ConfigureAwait(false);
            }
        }

        ProjectFile? project = ProjectTarget.Project?.Project;
        string title = project?.Name is { Length: > 0 } name ? name : Path.GetFileNameWithoutExtension(path);
        OpenApiResult result = OpenApiDocument.Build(title, project?.Version is { Length: > 0 } version ? version : "1.0.0", facts);
        if (hasLogin)
        {
            result = result with { Rules = [.. result.Rules, LoginRule] };
        }

        string text = OpenApiDocument.Text(result.Document);
        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(destination));
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            await File.WriteAllTextAsync(destination, text, stop).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await WebCommand.FailAsync(Command, path, ["The file '" + ShownPaths.Slashes(destination) + "' could not be written."], input.Json, output, error, stop).ConfigureAwait(false);
        }

        IReadOnlyList<OpenApiChange> changes = older is null ? [] : OpenApiCompare.Changes(older, result.Document);
        bool breaking = changes.Any(static change => change.Breaking);
        int code = breaking ? ExitCodes.Failures : ExitCodes.Success;
        if (input.Json)
        {
            await SingleFileCommands.WriteJsonAsync(output, Command, path, breaking ? "breaking" : "written", code, [], [], writer =>
            {
                writer.WriteString("written", ShownPaths.Slashes(destination));
                writer.WriteNumber("routes", facts.Routes.Count);
                writer.WriteStartArray("rulesOpenApiCannotHold");
                foreach (string rule in result.Rules)
                {
                    writer.WriteStringValue(rule);
                }

                writer.WriteEndArray();
                writer.WriteStartArray("changes");
                foreach (OpenApiChange change in changes)
                {
                    writer.WriteStartObject();
                    writer.WriteBoolean("breaking", change.Breaking);
                    writer.WriteString("route", change.Route);
                    writer.WriteString("change", change.Text);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }, stop).ConfigureAwait(false);
            return code;
        }

        await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"Wrote {ShownPaths.Slashes(destination)} with {facts.Routes.Count} {(facts.Routes.Count == 1 ? "route" : "routes")} (OpenAPI {OpenApiDocument.Version}).").AsMemory(), stop).ConfigureAwait(false);
        if (result.Rules.Count > 0)
        {
            await output.WriteLineAsync("Rules OpenAPI cannot hold, kept by the server:".AsMemory(), stop).ConfigureAwait(false);
            foreach (string rule in result.Rules)
            {
                await output.WriteLineAsync(("  " + rule).AsMemory(), stop).ConfigureAwait(false);
            }
        }

        if (older is not null)
        {
            await output.WriteLineAsync((changes.Count == 0 ? "No changes against the older file." : "Changes against the older file:").AsMemory(), stop).ConfigureAwait(false);
            foreach (OpenApiChange change in changes)
            {
                await output.WriteLineAsync(("  " + change.Line).AsMemory(), stop).ConfigureAwait(false);
            }

            int count = changes.Count(static change => change.Breaking);
            if (count > 0)
            {
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{count} breaking {(count == 1 ? "change" : "changes")}.").AsMemory(), stop).ConfigureAwait(false);
            }
        }

        return code;
    }
}
