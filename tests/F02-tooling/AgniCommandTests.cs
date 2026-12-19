using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class AgniCommandTests
{
    private static readonly string[] CommandNames =
        ["new", "build", "run", "test", "fmt", "check", "verify", "contracts", "spec", "audit", "explain", "add", "doc", "assist", "edit"];

    private static async Task<(int Code, string Out, string Err)> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    [Test(Smoke = true)]
    private static async Task Help_lists_every_approved_command(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken, "--help").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        foreach (string name in CommandNames)
        {
            Check.True(output.Contains($"  {name} ", StringComparison.Ordinal), $"help lists {name}");
        }

        Check.Contains("Exit codes: 0 success, 1 the command ran and found failures, 2 usage error", output);
        Check.Contains("3 the command is not built yet, 130 stopped with Ctrl+C", output);
        Check.Contains("70 means Agni stopped the program", output);
    }

    [Test]
    private static async Task No_arguments_shows_help(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        Check.Contains("Usage: agni <command>", output);
    }

    [Test]
    private static async Task Command_catalog_matches_the_approved_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.SameItems(CommandNames, CommandCatalog.All.Select(c => c.Name).ToList());
    }

    [Test(Smoke = true)]
    private static async Task Version_is_printed(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken, "--version").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        Check.Equal(AgniCommandLine.Version, output.Trim(), "version text");
        Check.True(output.Trim().Length > 0, "version is not empty");
    }

    [Test]
    private static async Task Version_in_json(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken, "--version", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        using JsonDocument doc = JsonDocument.Parse(output);
        Check.Equal("version", doc.RootElement.GetProperty("command").GetString(), "command");
        Check.Equal(AgniCommandLine.Version, doc.RootElement.GetProperty("version").GetString(), "version");
    }

    [Test]
    private static async Task Command_help_names_options_and_no_feature_number(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken, "test", "--help").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        Check.Contains("--feature <id>", output);
        Check.Contains("--changed", output);
        Check.Contains("--generated", output);
        Check.Contains("--json", output);
        Check.Contains("Status: works on one .agni file; the rest is not built yet.", output);
        Check.DoesNotContain("F03", output);
    }

    [Test]
    private static async Task Command_help_in_json(CancellationToken cancellationToken)
    {
        (int code, string output, _) = await RunAsync(cancellationToken, "verify", "--help", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code");
        using JsonDocument doc = JsonDocument.Parse(output);
        Check.Equal("help", doc.RootElement.GetProperty("command").GetString(), "command");
        Check.Equal("verify", doc.RootElement.GetProperty("topic").GetString(), "topic");
        Check.Contains("--bounded <n>", doc.RootElement.GetProperty("text").GetString()!);
    }

    [Test(Smoke = true)]
    private static async Task Every_unavailable_command_explains_its_status_without_a_feature_number(CancellationToken cancellationToken)
    {
        var expected = new Dictionary<string, string>
        {
            ["new"] = "F02", ["build"] = "F02", ["run"] = "F02", ["fmt"] = "F02", ["test"] = "F03",
            ["check"] = "F19", ["verify"] = "F19", ["contracts"] = "F17", ["spec"] = "F32",
            ["audit"] = "F33", ["explain"] = "F33", ["add"] = "F35", ["doc"] = "F35", ["assist"] = "F37", ["edit"] = "F38",
        };
        Check.Equal(CommandNames.Length, expected.Count, "every command has a feature");
        foreach ((string name, string feature) in expected)
        {
            (int code, string output, string error) = await RunAsync(cancellationToken, name).ConfigureAwait(false);
            Check.Equal(ExitCodes.NotBuiltYet, code, name + " exit code");
            Check.Equal(string.Empty, output, name + " standard output");
            Check.Contains($"'agni {name}' is not built yet.", error);
            Check.True(!error.Contains(feature, StringComparison.Ordinal), name + " names no feature number");
        }
    }

    [Test]
    private static async Task Not_built_exit_code_is_distinct(CancellationToken cancellationToken)
    {
        await Task.Yield();
        int[] codes = [ExitCodes.Success, ExitCodes.Failures, ExitCodes.Usage, ExitCodes.NotBuiltYet];
        Check.Equal(4, codes.Distinct().Count(), "distinct codes");
        Check.Equal(3, ExitCodes.NotBuiltYet, "not built yet");
    }

    [Test(Smoke = true)]
    private static async Task Json_answer_for_a_command_that_is_not_built(CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await RunAsync(cancellationToken, "build", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.NotBuiltYet, code, "exit code");
        Check.Equal(string.Empty, error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(output);
        JsonElement root = doc.RootElement;
        Check.Equal("build", root.GetProperty("command").GetString(), "command");
        Check.True(!root.GetProperty("ok").GetBoolean(), "ok is false");
        Check.Equal("not-available", root.GetProperty("status").GetString(), "status");
        Check.True(!root.TryGetProperty("feature", out _), "feature omitted");
        Check.Equal(3, root.GetProperty("exitCode").GetInt32(), "exitCode");
        Check.Contains("not built yet", root.GetProperty("message").GetString()!);
    }

    [Test]
    private static async Task Json_flag_works_before_or_after_the_command(CancellationToken cancellationToken)
    {
        (int codeA, string a, _) = await RunAsync(cancellationToken, "--json", "check").ConfigureAwait(false);
        (int codeB, string b, _) = await RunAsync(cancellationToken, "check", "--json").ConfigureAwait(false);
        Check.Equal(codeA, codeB, "exit codes");
        Check.Equal(a, b, "same JSON");
        using JsonDocument doc = JsonDocument.Parse(a);
        Check.True(!doc.RootElement.TryGetProperty("feature", out _), "feature omitted");
    }

    [Test]
    private static async Task Documented_options_are_accepted_but_still_not_built(CancellationToken cancellationToken)
    {
        string[][] lines =
        [
            ["test", "--feature", "F14"],
            ["test", "--changed"],
            ["test", "--generated"],
            ["test", "--feature", "F14", "--changed", "--json"],
            ["verify", "--bounded", "8"],
            ["spec", "--second-opinion"],
            ["run"],
            ["spec", "pricing.agni"],
            ["add", "pricing"],
        ];
        foreach (string[] line in lines)
        {
            (int code, _, _) = await RunAsync(cancellationToken, line).ConfigureAwait(false);
            Check.Equal(ExitCodes.NotBuiltYet, code, string.Join(' ', line));
        }
    }

    [Test(Smoke = true)]
    private static async Task Unknown_command_suggests_the_nearest(CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await RunAsync(cancellationToken, "biuld").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Equal(string.Empty, output, "standard output");
        Check.Contains("Unknown command 'biuld'. Did you mean 'build'?", error);
    }

    [Test]
    private static async Task Unknown_command_without_a_close_match_points_to_help(CancellationToken cancellationToken)
    {
        (int code, _, string error) = await RunAsync(cancellationToken, "frobnicate").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Contains("Unknown command 'frobnicate'", error);
        Check.DoesNotContain("Did you mean", error);
        Check.Contains("agni --help", error);
    }

    [Test]
    private static async Task Unknown_command_in_json(CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await RunAsync(cancellationToken, "tset", "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Equal(string.Empty, error, "standard error");
        using JsonDocument doc = JsonDocument.Parse(output);
        Check.Equal("usage-error", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(2, doc.RootElement.GetProperty("exitCode").GetInt32(), "exitCode");
        JsonElement problems = doc.RootElement.GetProperty("problems");
        Check.Equal(1, problems.GetArrayLength(), "problem count");
        Check.Contains("Did you mean 'test'?", problems[0].GetString()!);
    }

    [Test]
    private static async Task Edit_distance_counts_single_letter_changes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, CommandCatalog.EditDistance("test", "test"), "same");
        Check.Equal(2, CommandCatalog.EditDistance("tets", "test"), "transposition is two changes");
        Check.Equal(3, CommandCatalog.EditDistance("kitten", "sitting"), "kitten");
        Check.Equal(4, CommandCatalog.EditDistance("", "test"), "empty");
        Check.Equal("check", CommandCatalog.Suggest("chek"), "suggestion");
        Check.True(CommandCatalog.Suggest("x") is null, "no suggestion for a short unrelated word");
    }

    [Test]
    private static async Task Unknown_option_is_a_usage_error(CancellationToken cancellationToken)
    {
        (int code, _, string error) = await RunAsync(cancellationToken, "build", "--fast").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Contains("The command 'build' has no option '--fast'", error);
    }

    [Test]
    private static async Task Option_of_another_command_is_refused(CancellationToken cancellationToken)
    {
        (int code, _, string error) = await RunAsync(cancellationToken, "build", "--bounded", "3").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Contains("has no option '--bounded'", error);
    }

    [Test]
    private static async Task Bad_option_values_are_explained(CancellationToken cancellationToken)
    {
        string[][] wrong =
        [
            ["verify", "--bounded"],
            ["verify", "--bounded", "0"],
            ["verify", "--bounded", "many"],
            ["verify", "--bounded", "1001"],
            ["test", "--feature"],
            ["test", "--feature", "--json"],
        ];
        foreach (string[] line in wrong)
        {
            (int code, string output, string error) = await RunAsync(cancellationToken, line).ConfigureAwait(false);
            Check.Equal(ExitCodes.Usage, code, string.Join(' ', line));
            Check.True(error.Length + output.Length > 0, "explanation for " + string.Join(' ', line));
        }
    }

    [Test]
    private static async Task Option_before_any_command_is_a_usage_error(CancellationToken cancellationToken)
    {
        (int code, _, string error) = await RunAsync(cancellationToken, "--bogus").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Contains("Unknown option '--bogus'", error);
    }

    [Test]
    private static async Task Version_cannot_be_combined_with_a_command(CancellationToken cancellationToken)
    {
        (int code, _, string error) = await RunAsync(cancellationToken, "build", "--version").ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, code, "exit code");
        Check.Contains("--version cannot be combined", error);
    }

    [Test]
    private static async Task Every_problem_is_reported_not_just_the_first(CancellationToken cancellationToken)
    {
        (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(["test", "--x", "--y"]);
        Check.True(input is null, "no input when there are problems");
        Check.Equal(2, problems.Count, "problem count");
    }

    [Test]
    private static async Task Parse_keeps_operands_and_option_values(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(["test", "Pricing*", "--feature", "F14", "--json"]);
        Check.Equal(0, problems.Count, "problems");
        Check.True(input is { Kind: RequestKind.Command, Json: true }, "kind and json");
        Check.SameItems(["Pricing*"], input!.Operands);
        Check.Equal("F14", input.Options["--feature"], "feature value");
    }

    [Test(Smoke = true)]
    private static async Task Cancelled_token_stops_the_command_with_130(CancellationToken cancellationToken)
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync().ConfigureAwait(false);
        (int code, string output, string error) = await RunAsync(cancelled.Token, "build").ConfigureAwait(false);
        Check.Equal(ExitCodes.Cancelled, code, "exit code");
        Check.Equal(string.Empty, output, "standard output");
        Check.Contains("Cancelled.", error);
    }

    [Test]
    private static async Task Cancelling_while_writing_stops_the_command(CancellationToken cancellationToken)
    {
        using var cancelled = new CancellationTokenSource();
        using var output = new CancelOnWriteWriter(cancelled);
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(["--help"], output, error, cancelled.Token).ConfigureAwait(false);
        Check.Equal(ExitCodes.Cancelled, code, "exit code");
    }

    [Test]
    private static async Task Real_program_prints_help_and_version(CancellationToken cancellationToken)
    {
        ProcessResult help = await Agni.RunAsync(cancellationToken, "--help").ConfigureAwait(false);
        Check.Equal(0, help.ExitCode, "help exit code");
        Check.Contains("Commands:", help.Output);
        ProcessResult version = await Agni.RunAsync(cancellationToken, "--version").ConfigureAwait(false);
        Check.Equal(0, version.ExitCode, "version exit code");
        Check.Equal(AgniCommandLine.Version, version.Output.Trim(), "version");
    }

    [Test]
    private static async Task Real_program_exit_codes_and_json(CancellationToken cancellationToken)
    {
        ProcessResult notBuilt = await Agni.RunAsync(cancellationToken, "test", "--json").ConfigureAwait(false);
        Check.Equal(3, notBuilt.ExitCode, "not built exit code");
        using JsonDocument doc = JsonDocument.Parse(notBuilt.Output);
        Check.True(!doc.RootElement.TryGetProperty("feature", out _), "feature omitted");
        ProcessResult usage = await Agni.RunAsync(cancellationToken, "biuld").ConfigureAwait(false);
        Check.Equal(2, usage.ExitCode, "usage exit code");
        Check.Contains("Did you mean 'build'?", usage.Error);
    }

    private sealed class CancelOnWriteWriter(CancellationTokenSource source) : StringWriter
    {
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            source.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return base.WriteLineAsync(buffer, cancellationToken);
        }
    }
}
