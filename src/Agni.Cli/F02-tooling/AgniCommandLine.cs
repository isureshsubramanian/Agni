using System.Reflection;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;

namespace Agni.Cli;

public static class AgniCommandLine
{
    private static readonly AsyncLocal<string?> RunningCommand = new();

    public static string Version
    {
        get
        {
            string? text = typeof(AgniCommandLine).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrEmpty(text))
            {
                return "0.0.0";
            }

            int plus = text.IndexOf('+', StringComparison.Ordinal);
            return plus >= 0 ? text[..plus] : text;
        }
    }

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        string? command = null;
        RunningCommand.Value = args.FirstOrDefault(static arg => !arg.StartsWith('-')) is { } word ? CommandCatalog.Find(word)?.Name : null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(args);
            command = input?.Command?.Name ?? RunningCommand.Value;
            InternalError.ThrowIfTestHookIsSet();
            if (input is null)
            {
                return await ReportUsageAsync(problems, CommandLineInput.AsksForJson(args), output, error, cancellationToken)
                    .ConfigureAwait(false);
            }

            return input.Kind switch
            {
                RequestKind.Version => await WriteAsync(input.Json, output, Version, Json("version", w => w.WriteString("version", Version)), cancellationToken).ConfigureAwait(false),
                RequestKind.Help => await WriteHelpAsync(input, output, cancellationToken).ConfigureAwait(false),
                _ => await RunCommandAsync(input, output, error, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (OperationCanceledException)
        {
            if (CommandLineInput.AsksForJson(args))
            {
                string json = FailureJson(command ?? RunningCommand.Value, "cancelled", "Cancelled.", ExitCodes.Cancelled);
                await output.WriteLineAsync(json.AsMemory(), CancellationToken.None).ConfigureAwait(false);
                return ExitCodes.Cancelled;
            }

            await error.WriteLineAsync("Cancelled.".AsMemory(), CancellationToken.None).ConfigureAwait(false);
            return ExitCodes.Cancelled;
        }
        catch (Exception exception) when (FileProblem.Find(exception) is { } problem)
        {
            return await FileProblem.ReportAsync(problem, command, CommandLineInput.AsksForJson(args), args.Contains("--msbuild"), output, error)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return await InternalError
                .ReportAsync(exception, args, command, CommandLineInput.AsksForJson(args), output, error)
                .ConfigureAwait(false);
        }
    }

    private static async Task<int> RunCommandAsync(
        CommandLineInput input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        CommandInfo command = input.Command!;
        if (command.Name == NewCommand.Name)
        {
            return await NewCommand.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command.Name == AddCommand.Name)
        {
            return await AddCommand.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command.Name == McpServer.Name)
        {
            if (input.Operands.Count != 0)
            {
                return await ReportUsageAsync(["'agni mcp' takes no operands."], input.Json, output, error, cancellationToken)
                    .ConfigureAwait(false);
            }

            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
            return await McpServer.RunAsync(reader, output, error, cancellationToken).ConfigureAwait(false);
        }

        int? handled = await SingleFileCommands.TryRunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        if (handled is int code)
        {
            return code;
        }

        string message = $"'agni {command.Name}' is not built yet.";
        if (SingleFileCommands.IsBuilt(command.Name))
        {
            message += $" Today it works on one file, as in 'agni {command.Name} hello.agni'.";
        }
        if (input.Json)
        {
            string json = FailureJson(command.Name, "not-available", message, ExitCodes.NotBuiltYet);
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.NotBuiltYet;
    }

    private static async Task<int> WriteHelpAsync(CommandLineInput input, TextWriter output, CancellationToken cancellationToken)
    {
        string text = input.Command is null ? TopHelp() : CommandHelp(input.Command);
        string json = Json("help", w =>
        {
            if (input.Command is not null)
            {
                w.WriteString("topic", input.Command.Name);
            }

            w.WriteString("text", text);
        });
        return await WriteAsync(input.Json, output, text, json, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> WriteAsync(bool asJson, TextWriter output, string text, string json, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync((asJson ? json : text).AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    internal static async Task<int> ReportUsageAsync(
        IReadOnlyList<string> problems,
        bool asJson,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (asJson)
        {
            string json = Json(null, w =>
            {
                w.WriteString("command", RunningCommand.Value);
                w.WriteBoolean("ok", false);
                w.WriteString("status", "usage-error");
                w.WriteNumber("exitCode", ExitCodes.Usage);
                w.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
                w.WriteStartArray("diagnostics");
                w.WriteEndArray();
                w.WriteStartArray("problems");
                foreach (string problem in problems)
                {
                    w.WriteStringValue(problem);
                }

                w.WriteEndArray();
            });
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            foreach (string problem in problems)
            {
                await error.WriteLineAsync(problem.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return ExitCodes.Usage;
    }

    internal static string FailureJson(string? command, string status, string message, int exitCode, Action<Utf8JsonWriter>? extra = null) =>
        Json(null, w =>
        {
            w.WriteString("command", command);
            w.WriteBoolean("ok", false);
            w.WriteString("status", status);
            w.WriteString("message", message);
            w.WriteNumber("exitCode", exitCode);
            w.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
            w.WriteStartArray("diagnostics");
            w.WriteEndArray();
            extra?.Invoke(w);
        });

    internal static string Json(string? command, Action<Utf8JsonWriter> fields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (command is not null)
            {
                writer.WriteString("command", command);
                if (command is "help" or "version")
                {
                    writer.WriteBoolean("ok", true);
                }
            }

            fields(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string TopHelp()
    {
        var text = new StringBuilder();
        text.AppendLine("agni - the Agni programming language for .NET");
        text.AppendLine();
        text.AppendLine("Usage: agni <command> [options]");
        text.AppendLine("       agni <command> --help");
        text.AppendLine("       agni --version");
        text.AppendLine();
        text.AppendLine("Commands:");
        foreach (CommandInfo command in CommandCatalog.All)
        {
            text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  {command.Name,-10} {command.Summary}");
        }

        text.AppendLine();
        text.AppendLine("Options for every command:");
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  {CommandCatalog.Json.Name,-10} {CommandCatalog.Json.Description}");
        text.AppendLine("  --help     show help");
        text.AppendLine();
        text.Append(ExitCodeHelp);
        return text.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    public static string CommandHelp(CommandInfo command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var text = new StringBuilder();
        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"agni {command.Name} - {command.Summary}");
        text.AppendLine();
        text.AppendLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Usage: agni {command.Name} {command.OperandHelp} [options]").Replace("  ", " ", StringComparison.Ordinal));
        text.AppendLine();
        text.AppendLine("Options:");
        foreach (OptionInfo option in command.Options)
        {
            string name = option.ValueName is null ? option.Name : option.Name + " " + option.ValueName;
            text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  {name,-18} {option.Description}");
        }

        text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"  {CommandCatalog.Json.Name,-18} {CommandCatalog.Json.Description}");
        text.AppendLine();
        text.AppendLine(command.Name is NewCommand.Name or AddCommand.Name or McpServer.Name ? "Status: built."
            : SingleFileCommands.IsBuilt(command.Name)
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Status: works on one .agni file; the rest is not built yet.")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Status: not built yet."));
        string? detail = command.Name == McpServer.Name ? McpServer.Detail : SingleFileCommands.Detail(command.Name);
        if (detail is not null)
        {
            text.AppendLine(detail);
        }
        text.AppendLine();
        text.Append(ExitCodeHelp);
        return text.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    private const string ExitCodeHelp = """
        Exit codes: 0 success, 1 the command ran and found failures, 2 usage error,
        3 the command is not built yet, 130 stopped with Ctrl+C.
        'agni run' ends with the program's own exit code; 70 means Agni stopped the program,
        and 141 that nothing reads the program's output any more.
        70 from any other command means agni itself has a bug (internal error).
        """;
}
