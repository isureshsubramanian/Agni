using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Cli;

internal static class WebCommand
{
    public const string Name = "web";

    public const string Routes = "routes";

    public const string Check = "check";

    public const string Describe = "describe";

    public const string OutOption = "--out";

    public const string CompareOption = "--compare";

    public const string Usage = "Write agni web routes, check, describe, tables, first-account or restart-phone, followed by one .agni file.";

    public static OptionInfo Out { get; } = new(OutOption, "<file>", "with describe: write the OpenAPI file here instead of beside the program");

    public static OptionInfo Compare { get; } = new(CompareOption, "<file>", "with describe: name the breaking and harmless changes against an older OpenAPI file");

    public static OptionInfo Email { get; } = new(WebAccountsCommand.EmailOption, "<address>", "with first-account or restart-phone, the address of the manager");

    public const string Detail =
        "routes lists one line per route and static line, sorted by address: method, who may call, needs, limits, inputs, answers, failure statuses, tables, labels and whether a public one waits for approval. "
        + "check tests the settings of this installation without starting the server: every WEB_ setting, the program's own settings, the certificate, the listen addresses, the built static files, the database, the key and tables of the login, and .NET; it never shows a value. "
        + "describe writes an OpenAPI 3.1 file, name.openapi.json beside the program, and lists the rules OpenAPI cannot hold; with --compare it names the breaking changes and gives 1 when there is one. All three change nothing in the program. "
        + "tables prints the script of the login tables for the database kind in agni.toml and changes nothing. "
        + "first-account, with --email, prints a one-time code for the first manager, valid for 30 minutes; it is refused once a manager exists. "
        + "restart-phone, with --email, prints a one-time code for the last manager who lost the phone, valid for 30 minutes and only together with their password; it is refused while another manager can sign in.";

    public static string? FileOperand(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return UsageProblem(input) is null && input.Operands is [Routes or Check or Describe or WebAccountsCommand.Tables or WebAccountsCommand.FirstAccount or WebAccountsCommand.RestartPhone, var file] ? file : null;
    }

    public static string? UsageProblem(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        bool describing = input.Operands.Count > 0 && input.Operands[0] == Describe;
        if (!describing && (input.Options.ContainsKey(OutOption) || input.Options.ContainsKey(CompareOption)))
        {
            return "--out and --compare belong to agni web describe.";
        }

        if (input.Options.ContainsKey(WebAccountsCommand.EmailOption) && !(input.Operands.Count > 0 && (input.Operands[0] is WebAccountsCommand.FirstAccount or WebAccountsCommand.RestartPhone)))
        {
            return "--email belongs to agni web first-account and restart-phone.";
        }

        if (input.Options.GetValueOrDefault(OutOption) is { } written && !written.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return "--out names a .json file, as in --out shop.openapi.json.";
        }

        return null;
    }

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        string action = input.Operands[0];
        string command = Name + " " + action;
        if (!ProjectTarget.Current.IsWeb)
        {
            return await FailAsync(command, source.Path, ["agni web works on a program whose agni.toml has a [web] part."], input.Json, output, error, stop).ConfigureAwait(false);
        }

        if (ProjectTarget.Project is { } project)
        {
            project.KeepsLock = true;
        }

        CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, source.Text, stop).ConfigureAwait(false);
        if (program.HasErrors)
        {
            Diagnostic[] errors = [.. program.AllDiagnostics.Where(static d => d.Severity == Severity.Error)];
            if (input.Json)
            {
                await SingleFileCommands.WriteJsonAsync(output, command, source.Path, "errors", ExitCodes.Failures, errors, [], _ => { }, stop).ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, errors, [], stop).ConfigureAwait(false);
                await error.WriteLineAsync(SingleFileCommands.Summary(source.Path, errors, []).AsMemory(), stop).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        CoreProgram core = await DeepWork.RunAsync(
            () => LibraryProvided.ForProjectVerification(CoreLowering.LowerProgram(program, stop), ProjectTarget.Project), stop).ConfigureAwait(false);
        WebFacts facts = await RouteFactsReader.ReadAsync(program, core, stop).ConfigureAwait(false);
        return action switch
        {
            Routes => await WebRoutesCommand.WriteAsync(source.Path, facts, input.Json, output, stop).ConfigureAwait(false),
            Check => await WebCheckCommand.RunAsync(source.Path, program, core, facts, input.Json, output, error, stop).ConfigureAwait(false),
            _ => await WebDescribeCommand.RunAsync(source.Path, facts, ProgramCommands.InFileOrder(program).Any(static file => file.AccountsLines.Count > 0), input, output, error, stop).ConfigureAwait(false),
        };
    }

    public static async Task<int> FailAsync(string command, string path, IReadOnlyList<string> problems, bool json, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(problems);
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, command, path, "errors", ExitCodes.Failures, [], problems, _ => { }, stop).ConfigureAwait(false);
        }
        else
        {
            foreach (string problem in problems)
            {
                await error.WriteLineAsync(("error: " + problem).AsMemory(), stop).ConfigureAwait(false);
            }
        }

        return ExitCodes.Failures;
    }
}
