using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;
using Agni.Tests.Functions;
using Agni.Tooling;

namespace Agni.Tests.Tooling;

internal static class AgniCommandTests
{
    private static readonly string[] CommandNames =
        ["new", "build", "database", "run", "test", "fmt", "check", "verify", "contracts", "spec", "audit", "explain", "add", "doc", "mcp", "assist", "edit"];

    private static async Task<(int Code, string Out, string Err)> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString(), error.ToString());
    }

    [Test(Smoke = true)]
    private static Task Command_help_and_usage_errors(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("help version and executable command line", Help_version_and_executable_command_line),
                ("command failures and cancellation", Command_failures_and_cancellation),
                ("single file commands refuse extra words", Owner171CliTests.Single_file_commands_refuse_extra_words),
            ],
            cancellationToken);

    private static Task Help_version_and_executable_command_line(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Help", Help_describes_the_command_line),
                ("Command catalog", Command_catalog_matches_the_approved_list),
                ("Version", Version_is_reported_in_text_and_json),
                ("Executable entry point", Executable_reports_help_version_and_usage),
                ("Help for internal error exit code", Owner202To212CliTests.Help_names_exit_code_70_for_an_internal_error),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Help_describes_the_command_line(CancellationToken cancellationToken)
    {
        (string Label, string[] Args, int ExitCode, Action<string, string>? CheckOutput)[] rows =
        [
            ("build help describes standalone and managed output", ["build", "--help"], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("Native AOT", output);
                Check.Contains("--msbuild", output);
                Check.Contains(".NET DLL", output);
            }),
            ("run help says where the program is compiled", ["run", "--help"], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("private temporary folder", output);
            }),
            ("top help shows the top-level help invocation", ["--help"], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("agni --help", output);
            }),
            ("help lists every approved command", ["--help"], ExitCodes.Success, static (output, error) =>
            {
                foreach (string name in CommandNames)
                {
                    Check.True(output.Contains($"  {name} ", StringComparison.Ordinal), $"help lists {name}");
                }

                Check.Contains("Exit codes: 0 success, 1 the command ran and found failures, 2 usage error", output);
                Check.Contains("3 the command is not built yet, 130 stopped with Ctrl+C", output);
                Check.Contains("70 means Agni stopped the program", output);
            }),
            ("no arguments shows help", [], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("Usage: agni <command>", output);
            }),
            ("command help names options and no feature number", ["test", "--help"], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("--feature <id>", output);
                Check.Contains("--changed", output);
                Check.Contains("--generated", output);
                Check.Contains("--json", output);
                Check.Contains("Usage: agni test <file.agni> [name filter]", output);
                Check.Contains("each file once", output);
                Check.DoesNotContain("F03", output);
            }),
            ("add help names the package and version option", ["add", "--help"], ExitCodes.Success, static (output, _) =>
            {
                Check.Contains("Usage: agni add <name>", output);
                Check.Contains("--version <v>", output);
                Check.Contains("latest stable", output);
                Check.Contains("--help", output);
            }),
            ("command help in json", ["verify", "--help", "--json"], ExitCodes.Success, static (output, _) =>
            {
                using JsonDocument doc = JsonDocument.Parse(output);
                Check.Equal("help", doc.RootElement.GetProperty("command").GetString(), "command");
                Check.Equal("verify", doc.RootElement.GetProperty("topic").GetString(), "topic");
                Check.Contains("--bounded <n>", doc.RootElement.GetProperty("text").GetString()!);
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, code, "exit code");
                row.CheckOutput?.Invoke(output, error);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Command_catalog_matches_the_approved_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.SameItems(CommandNames, CommandCatalog.All.Select(c => c.Name).ToList());
    }

    private static async Task Version_is_reported_in_text_and_json(CancellationToken cancellationToken)
    {
        (string Label, string[] Args, int ExitCode, Action<string, string>? CheckOutput)[] rows =
        [
            ("version is printed", ["--version"], ExitCodes.Success, static (output, _) =>
            {
                Check.Equal(AgniCommandLine.Version, output.Trim(), "version text");
                Check.True(output.Trim().Length > 0, "version is not empty");
            }),
            ("version in json", ["--version", "--json"], ExitCodes.Success, static (output, _) =>
            {
                using JsonDocument doc = JsonDocument.Parse(output);
                Check.Equal("version", doc.RootElement.GetProperty("command").GetString(), "command");
                Check.Equal(AgniCommandLine.Version, doc.RootElement.GetProperty("version").GetString(), "version");
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, code, "exit code");
                row.CheckOutput?.Invoke(output, error);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static Task Command_failures_and_cancellation(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Unavailable commands", Unavailable_commands_report_their_status),
                ("Unknown commands", Unknown_commands_report_usage_errors),
                ("Invalid options", Invalid_options_report_usage_errors),
                ("Bad option values", Bad_option_values_are_explained),
                ("Parser recovery", Parser_reports_problems_and_keeps_valid_arguments),
                ("Cancellation", Command_reports_cancellation),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Unavailable_commands_report_their_status(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("every command without a file says that it needs one", static async cancellationToken =>
            {
                var expected = new Dictionary<string, string>
                {
                    ["build"] = "F02", ["run"] = "F02", ["test"] = "F03", ["fmt"] = "F02",
                    ["check"] = "F19", ["verify"] = "F19", ["contracts"] = "F17",
                    ["doc"] = "F35", ["edit"] = "F38",
                };
                Check.SameItems(CommandNames.Where(static name => name is not ("new" or "database" or "spec" or "audit" or "explain" or "assist" or "add" or "mcp")).ToArray(), expected.Keys.ToArray());
                foreach ((string name, string feature) in expected)
                {
                    (int code, string output, string error) = await RunAsync(cancellationToken, name).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, code, name + " exit code");
                    Check.Equal(string.Empty, output, name + " standard output");
                    Check.Contains($"'agni {name}' needs an .agni file, as in 'agni {name} hello.agni'.", error);
                    Check.True(!error.Contains(feature, StringComparison.Ordinal), name + " names no feature number");
                }

                foreach (string built in new[] { "contracts", "doc" })
                {
                    (int helpCode, string help, _) = await RunAsync(cancellationToken, built, "--help").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Success, helpCode, built + " help exit code");
                    Check.Contains($"Usage: agni {built} <file.agni", help);
                    Check.DoesNotContain("not built yet.", help);
                }

            }),
            ("spec, audit and assist validate file operands", static async cancellationToken =>
            {
                (int bare, string bareOutput, string bareError) = await RunAsync(cancellationToken, "assist").ConfigureAwait(false);
                Check.Equal(ExitCodes.Usage, bare, "assist without a file is a usage error");
                Check.Equal(string.Empty, bareOutput, "assist standard output");
                Check.DoesNotContain("not built yet", bareError);
                foreach (string command in new[] { "spec", "audit", "assist" })
                {
                    (int code, string output, string error) = await RunAsync(cancellationToken, command, "missing.agni").ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, code, command + " exit code");
                    Check.Equal(string.Empty, output, command + " standard output");
                    Check.Contains("was not found", error);
                }
            }),
            ("explain requires a goal subject", static async cancellationToken =>
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, "explain").ConfigureAwait(false);
                Check.Equal(ExitCodes.Usage, code, "exit code");
                Check.Equal(string.Empty, output, "standard output");
                Check.Contains("AGNI3450", error);
            }),
            ("not built exit code is distinct", static async _ =>
            {
                await Task.Yield();
                int[] codes = [ExitCodes.Success, ExitCodes.Failures, ExitCodes.Usage, ExitCodes.NotBuiltYet];
                Check.Equal(4, codes.Distinct().Count(), "distinct codes");
                Check.Equal(3, ExitCodes.NotBuiltYet, "not built yet");
            }),
            ("json answer for a command without a file", static async cancellationToken =>
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, "build", "--json").ConfigureAwait(false);
                Check.Equal(ExitCodes.Usage, code, "exit code");
                Check.Equal(string.Empty, error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(output);
                JsonElement root = doc.RootElement;
                Check.Equal("build", root.GetProperty("command").GetString(), "command");
                Check.True(!root.GetProperty("ok").GetBoolean(), "ok is false");
                Check.Equal("usage-error", root.GetProperty("status").GetString(), "status");
                Check.True(root.TryGetProperty("formatVersion", out JsonElement formatVersion) && formatVersion.GetInt32() > 0, "formatVersion present");
                Check.True(root.TryGetProperty("diagnostics", out JsonElement diagnostics) && diagnostics.GetArrayLength() == 0, "diagnostics present and empty");
                Check.True(!root.TryGetProperty("feature", out _), "feature omitted");
                Check.Equal(2, root.GetProperty("exitCode").GetInt32(), "exitCode");
                Check.Contains("needs an .agni file", root.GetProperty("problems")[0].GetString()!);
            }),
            ("list bounds goals show the source expression", static async cancellationToken =>
            {
                using CliKit kit = CliKit.Open("explain-list-bounds");
                await kit.WriteAsync("lists.agni", "fn item(xs: List<Int>, i: Int) -> Int { return xs[i] }\n"
                    + "fn items(xs: List<Int>, i: Int) -> List<Int> { return xs[0..i] }\n", cancellationToken).ConfigureAwait(false);
                foreach ((string target, string source, string wording) in new[]
                    { ("lists.agni:1", "xs[i]", "list index"), ("lists.agni:2", "xs[0..i]", "list slice") })
                {
                    ProcessResult result = await kit.AgniAsync(cancellationToken, "explain", target).ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, result.Error);
                    Check.Contains(source, result.Output);
                    Check.Contains(wording, result.Output);
                    Check.DoesNotContain("cannot overflow", result.Output);
                }
            }),
            ("json flag works before or after the command", static async cancellationToken =>
            {
                (int codeA, string a, _) = await RunAsync(cancellationToken, "--json", "check").ConfigureAwait(false);
                (int codeB, string b, _) = await RunAsync(cancellationToken, "check", "--json").ConfigureAwait(false);
                Check.Equal(codeA, codeB, "exit codes");
                Check.Equal(a, b, "same JSON");
                using JsonDocument doc = JsonDocument.Parse(a);
                Check.True(!doc.RootElement.TryGetProperty("feature", out _), "feature omitted");
            }),
            ("documented options are accepted but still need a file", static async cancellationToken =>
            {
                string[][] lines =
                [
                    ["test", "--feature", "F14"],
                    ["test", "--changed"],
                    ["test", "--generated"],
                    ["test", "--feature", "F14", "--changed", "--json"],
                    ["verify", "--bounded", "8"],
                    ["contracts", "--approve", "--by", "Asha", "--seen", "keep-second-opinion-abcd"],
                    ["run"],
                ];
                foreach (string[] line in lines)
                {
                    (int code, _, _) = await RunAsync(cancellationToken, line).ConfigureAwait(false);
                    Check.Equal(ExitCodes.Usage, code, string.Join(' ', line));
                }

                (int specCode, _, string specError) = await RunAsync(cancellationToken, "spec", "missing.agni", "--second-opinion").ConfigureAwait(false);
                Check.Equal(ExitCodes.Usage, specCode, "spec with --second-opinion is built");
                Check.DoesNotContain("not built yet", specError);
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Unknown_commands_report_usage_errors(CancellationToken cancellationToken)
    {
        (string Label, string[] Args, int ExitCode, Action<string, string>? CheckOutput)[] rows =
        [
            ("unknown command suggests the nearest", ["biuld"], ExitCodes.Usage, static (output, error) =>
            {
                Check.Equal(string.Empty, output, "standard output");
                Check.Contains("Unknown command 'biuld'. Did you mean 'build'?", error);
            }),
            ("unknown command without a close match points to help", ["frobnicate"], ExitCodes.Usage, static (_, error) =>
            {
                Check.Contains("Unknown command 'frobnicate'", error);
                Check.DoesNotContain("Did you mean", error);
                Check.Contains("agni --help", error);
            }),
            ("unknown command in json", ["tset", "--json"], ExitCodes.Usage, static (output, error) =>
            {
                Check.Equal(string.Empty, error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(output);
                Check.Equal("usage-error", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(2, doc.RootElement.GetProperty("exitCode").GetInt32(), "exitCode");
                JsonElement problems = doc.RootElement.GetProperty("problems");
                Check.Equal(1, problems.GetArrayLength(), "problem count");
                Check.Contains("Did you mean 'test'?", problems[0].GetString()!);
                Check.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("command").ValueKind, "no known command");
            }),
            ("usage error in json has the common fields", ["check", "missing.agni", "--json"], ExitCodes.Usage, static (output, _) =>
            {
                using JsonDocument doc = JsonDocument.Parse(output);
                Check.Equal("check", doc.RootElement.GetProperty("command").GetString(), "command");
                Check.Equal(1, doc.RootElement.GetProperty("formatVersion").GetInt32(), "formatVersion");
                Check.Equal(0, doc.RootElement.GetProperty("diagnostics").GetArrayLength(), "diagnostics");
            }),
            ("test --save without --generated", ["test", "a.agni", "--save"], ExitCodes.Usage, static (_, error) =>
                Check.Equal("--save needs --generated, as in 'agni test math.agni --generated --save'.\n", error.ReplaceLineEndings("\n"), "message")),
        ];
        foreach (var row in rows)
        {
            try
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, code, "exit code");
                row.CheckOutput?.Invoke(output, error);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
        Check.Equal("contracts", CommandCatalog.Suggest("cntrcts"), "two missing letters");
        Check.Equal("contracts", CommandCatalog.Suggest("cntrs"), "several missing letters");
        Check.True(CommandCatalog.Suggest(new string('x', 65)) is null, "limit before edit distance");
        string[] names = ["calculate_total", "clctot_sum", "clctot", "other"];
        Check.SameItems(["clctot", "clctot_sum", "calculate_total"],
            NameRanking.Matches("clctot", names, static name => name));
        Check.Equal(32, NameRanking.Matches("a", Enumerable.Repeat("alpha", 100), static name => name).Count());
        Check.True(!NameRanking.Matches("z", Enumerable.Repeat("a", 1024).Append("z"), static name => name).Any(),
            "stop at the candidate limit");
    }

    private static async Task Invalid_options_report_usage_errors(CancellationToken cancellationToken)
    {
        (string Label, string[] Args, int ExitCode, Action<string, string>? CheckOutput)[] rows =
        [
            ("suggestions in help require an exact choice", ["--help", "cntrcts"], ExitCodes.Usage,
                static (_, error) => Check.Contains("Did you mean 'contracts'?", error)),
            ("an abbreviation never runs a command", ["cntrcts", "main.agni", "--approve"], ExitCodes.Usage,
                static (_, error) => Check.Contains("Unknown command 'cntrcts'", error)),
            ("unknown option is a usage error", ["build", "--fast"], ExitCodes.Usage, static (_, error) =>
            {
                Check.Contains("The command 'build' has no option '--fast'", error);
            }),
            ("option of another command is refused", ["build", "--bounded", "3"], ExitCodes.Usage, static (_, error) =>
            {
                Check.Contains("has no option '--bounded'", error);
            }),
            ("option before any command is a usage error", ["--bogus"], ExitCodes.Usage, static (_, error) =>
            {
                Check.Contains("Unknown option '--bogus'", error);
            }),
            ("version cannot be combined with a command", ["build", "--version"], ExitCodes.Usage, static (_, error) =>
            {
                Check.Contains("--version cannot be combined", error);
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                (int code, string output, string error) = await RunAsync(cancellationToken, row.Args).ConfigureAwait(false);
                Check.Equal(row.ExitCode, code, "exit code");
                row.CheckOutput?.Invoke(output, error);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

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

    private static async Task Parser_reports_problems_and_keeps_valid_arguments(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("every problem is reported not just the first", static async _ =>
            {
                (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(["test", "--x", "--y"]);
                Check.True(input is null, "no input when there are problems");
                Check.Equal(2, problems.Count, "problem count");
            }),
            ("parse keeps operands and option values", static async _ =>
            {
                await Task.Yield();
                (CommandLineInput? input, IReadOnlyList<string> problems) = CommandLineInput.Parse(["test", "Pricing*", "--feature", "F14", "--json"]);
                Check.Equal(0, problems.Count, "problems");
                Check.True(input is { Kind: RequestKind.Command, Json: true }, "kind and json");
                Check.SameItems(["Pricing*"], input!.Operands);
                Check.Equal("F14", input.Options["--feature"], "feature value");
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Command_reports_cancellation(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("cancelled token stops the command with 130", static async _ =>
            {
                using var cancelled = new CancellationTokenSource();
                await cancelled.CancelAsync().ConfigureAwait(false);
                (int code, string output, string error) = await RunAsync(cancelled.Token, "build").ConfigureAwait(false);
                Check.Equal(ExitCodes.Cancelled, code, "exit code");
                Check.Equal(string.Empty, output, "standard output");
                Check.Contains("Cancelled.", error);
            }),
            ("cancelled token gives one json answer", static async _ =>
            {
                using var cancelled = new CancellationTokenSource();
                await cancelled.CancelAsync().ConfigureAwait(false);
                (int code, string output, string error) = await RunAsync(cancelled.Token, "run", "--json").ConfigureAwait(false);
                Check.Equal(ExitCodes.Cancelled, code, "exit code");
                Check.Equal(string.Empty, error, "standard error");
                using JsonDocument doc = JsonDocument.Parse(output);
                Check.Equal("run", doc.RootElement.GetProperty("command").GetString(), "command");
                Check.Equal("cancelled", doc.RootElement.GetProperty("status").GetString(), "status");
                Check.Equal(ExitCodes.Cancelled, doc.RootElement.GetProperty("exitCode").GetInt32(), "exitCode");
            }),
            ("cancelling while writing stops the command", static async _ =>
            {
                using var cancelled = new CancellationTokenSource();
                using var output = new CancelOnWriteWriter(cancelled);
                using var error = new StringWriter();
                int code = await AgniCommandLine.RunAsync(["--help"], output, error, cancelled.Token).ConfigureAwait(false);
                Check.Equal(ExitCodes.Cancelled, code, "exit code");
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Executable_reports_help_version_and_usage(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("real program prints help and version", static async cancellationToken =>
            {
                ProcessResult help = await Agni.RunAsync(cancellationToken, "--help").ConfigureAwait(false);
                Check.Equal(0, help.ExitCode, "help exit code");
                Check.Contains("Commands:", help.Output);
                ProcessResult version = await Agni.RunAsync(cancellationToken, "--version").ConfigureAwait(false);
                Check.Equal(0, version.ExitCode, "version exit code");
                Check.Equal(AgniCommandLine.Version, version.Output.Trim(), "version");
            }),
            ("real program exit codes and json", static async cancellationToken =>
            {
                ProcessResult withoutFile = await Agni.RunAsync(cancellationToken, "test", "--json").ConfigureAwait(false);
                Check.Equal(2, withoutFile.ExitCode, "exit code without a file");
                using JsonDocument doc = JsonDocument.Parse(withoutFile.Output);
                Check.True(!doc.RootElement.TryGetProperty("feature", out _), "feature omitted");
                ProcessResult usage = await Agni.RunAsync(cancellationToken, "biuld").ConfigureAwait(false);
                Check.Equal(2, usage.ExitCode, "usage exit code");
                Check.Contains("Did you mean 'build'?", usage.Error);
            }),
        ];
        foreach (var row in rows)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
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
