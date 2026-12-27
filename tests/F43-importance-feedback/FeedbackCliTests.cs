using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.ImportanceFeedback;

internal static class FeedbackCliTests
{
    [Test(Smoke = true)]
    private static async Task Important_functions_require_a_valid_approval(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("check", Check_refuses_one_approval_on_an_important_function),
            ("run and build", Run_and_build_refuse_an_important_function_before_anything_runs),
            ("repeat approval", Approving_again_is_still_one_approval_and_keeps_the_important_list),
            ("renamed function", A_renamed_important_function_is_refused),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Check_refuses_one_approval_on_an_important_function(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-check", cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, "passes before it is marked important");
        await MarkImportantAsync(kit, cancellationToken, "withdraw").ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "refused");
        Check.Contains("feedback-bank.agni:2:4: error AGNI3100: withdraw is listed as important in feedback-bank.baseline.json and has 0 approval names", refused.Error);
        Check.Contains("feedback-bank.agni: 1 error.", refused.Error);
    }

    private static async Task Run_and_build_refuse_an_important_function_before_anything_runs(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-run-important", cancellationToken).ConfigureAwait(false);
        await MarkImportantAsync(kit, cancellationToken, "deposit").ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank, "--json").ConfigureAwait(false);
        Check.Equal(1, run.ExitCode, "run refused");
        using JsonDocument doc = JsonDocument.Parse(run.Output);
        Check.Equal("not-built", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal("AGNI3100", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "code");
        ProcessResult build = await kit.AgniAsync(cancellationToken, "build", Bank, "--msbuild").ConfigureAwait(false);
        Check.Equal(1, build.ExitCode, "build refused");
        Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built");
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "nothing ran, so nothing is flagged");
    }

    private static async Task Approving_again_is_still_one_approval_and_keeps_the_important_list(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-reapprove", cancellationToken).ConfigureAwait(false);
        await MarkImportantAsync(kit, cancellationToken, "withdraw").ConfigureAwait(false);
        await RecordWithdrawQualityAsync(kit, cancellationToken).ConfigureAwait(false);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve", "--by", "Asha").ConfigureAwait(false);
            Check.Equal(0, approval.ExitCode, approval.Error);
        }

        using JsonDocument doc = JsonDocument.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false));
        Check.Equal("withdraw", doc.RootElement.GetProperty("important")[0].GetString(), "the list is carried over");
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "still refused");
        Check.Contains("error AGNI3100", refused.Error);
    }

    private static async Task A_renamed_important_function_is_refused(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-renamed", cancellationToken).ConfigureAwait(false);
        await MarkImportantAsync(kit, cancellationToken, "transfer").ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, "refused");
        Check.Contains("feedback-bank.agni: error AGNI3101: feedback-bank.baseline.json lists transfer as important, but this file has no function transfer.", refused.Error);
    }

    [Test(Smoke = true)]
    private static async Task Runtime_promise_failures_set_flags(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("broken ensures", A_stopped_program_flags_the_broken_promise_for_re_review),
            ("broken requires", A_broken_requires_flags_the_promise_of_the_function_called),
            ("flag persists", The_flag_stays_through_more_runs_check_and_build),
            ("clear command in note", Stop_note_names_clear_for_the_flagged_function),
            ("unwritable baseline reports coded diagnostic", static async cancellationToken =>
            {
                if (OperatingSystem.IsWindows())
                {
                    return;
                }

                using CliKit kit = CliKit.Open("f43-readonly-baseline");
                string comment = new string('/', 2) + " Scores a flag.\n";
                string program = comment
                    + "fn score(flag: Bool) -> Int\n    ensures result >= 0\n{\n    if flag {\n        return -1\n    }\n    return 1\n}\n\n"
                    + "fn main() {\n    print(\"{score(true)}\")\n}\n";
                await kit.WriteAsync("probe.agni", program, cancellationToken).ConfigureAwait(false);
                Check.Equal(0, (await kit.AgniAsync(cancellationToken, "contracts", "probe.agni", "--approve").ConfigureAwait(false)).ExitCode, "approved");
                string baselinePath = Path.Combine(kit.Folder, "probe.baseline.json");
                string baselineBefore = await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false);
                try
                {
                    File.SetUnixFileMode(baselinePath, UnixFileMode.UserRead);
                    ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "probe.agni").ConfigureAwait(false);
                    Check.Equal(70, run.ExitCode, "program stopped on broken ensures");
                    Check.Contains("score broke its promise ensures result >= 0", run.Error);
                    Check.Contains("error AGNI3046", run.Error);
                    Check.DoesNotContain("internal error", run.Error);

                    ProcessResult runJson = await kit.AgniAsync(cancellationToken, "run", "probe.agni", "--json").ConfigureAwait(false);
                    Check.Equal(70, runJson.ExitCode, "program stopped in json mode");
                    using JsonDocument doc = JsonDocument.Parse(runJson.Output);
                    Check.Equal("AGNI3046", doc.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString(), "coded diagnostic in json");
                }
                finally
                {
                    File.SetUnixFileMode(baselinePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                Check.Equal(baselineBefore, await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false), "read-only baseline preserved");
            }),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_stopped_program_flags_the_broken_promise_for_re_review(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-flag", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "Agni stopped the program");
        Check.Equal("15\n7\n", run.Output, "the program ran up to the stop");
        Check.Contains(EnsuresStop + "\n", run.Error);
        Check.Contains("The promise 'ensures result >= 0' of withdraw is flagged for re-review in feedback-bank.baseline.json. 'agni audit feedback-bank.agni' lists it", run.Error);
        JsonElement[] flags = await FlagsAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, flags.Length, "one flag");
        Check.Equal("withdraw", flags[0].GetProperty("function").GetString(), "function");
        Check.Equal("ensures result >= 0", flags[0].GetProperty("promise").GetString(), "promise");
        Check.Equal(EnsuresStop, flags[0].GetProperty("stop").GetString(), "the stop message is kept");
        ProcessResult check = await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        Check.Equal(0, check.ExitCode, "the baseline with its flag is still a valid approval: " + check.Error);
    }

    private static async Task A_broken_requires_flags_the_promise_of_the_function_called(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-requires");
        string text = await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Bank, text.Replace("print(\"{withdraw(5, 9)}\")", "print(\"{deposit(5, 0)}\")", StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        await ApproveAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "stopped");
        Check.Contains("Agni stopped the program: the caller broke the promise requires amount > 0 of deposit at feedback-bank.agni:20:", run.Error);
        JsonElement[] flags = await FlagsAsync(kit, cancellationToken).ConfigureAwait(false);
        Check.Equal(1, flags.Length, "one flag");
        Check.Equal("deposit", flags[0].GetProperty("function").GetString(), "function");
        Check.Equal("requires amount > 0", flags[0].GetProperty("promise").GetString(), "promise");
    }

    private static async Task The_flag_stays_through_more_runs_check_and_build(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-stays", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        string flagged = await BaselineAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, again.ExitCode, "stopped again");
        Check.Contains("is flagged for re-review", again.Error);
        await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "build", Bank, "--msbuild").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "test", Bank).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Bank).ConfigureAwait(false);
        Check.Equal(flagged, await BaselineAsync(kit, cancellationToken).ConfigureAwait(false), "one flag per promise, and nothing but approval removes it");
    }

    private static async Task Stop_note_names_clear_for_the_flagged_function(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-clear-note", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "stopped");
        Check.Contains("only a person clears it, with 'agni contracts feedback-bank.agni --clear withdraw'.", run.Error);
        Check.DoesNotContain("--approve", run.Error);
    }

    [Test]
    private static async Task Without_a_baseline_a_stop_writes_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-no-baseline");
        await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "stopped");
        Check.DoesNotContain("re-review", run.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, BankBaseline)), "no baseline is made: nothing was approved, so nothing goes back for review");
    }

    [Test]
    private static async Task A_stop_that_breaks_no_promise_flags_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-overflow");
        string text = await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Bank, text.Replace("print(\"{withdraw(5, 9)}\")", "assert deposit(1, 1) > 5", StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        await ApproveAsync(kit, cancellationToken).ConfigureAwait(false);
        string before = await BaselineAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "stopped");
        Check.Contains("Agni stopped the program: assert failed", run.Error);
        Check.DoesNotContain("re-review", run.Error);
        Check.Equal(before, await BaselineAsync(kit, cancellationToken).ConfigureAwait(false), "the baseline is unchanged");
    }

    [Test]
    private static async Task Run_json_reports_the_flag(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-run-json", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", Bank, "--json").ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "stopped");
        Check.Equal(string.Empty, run.Error, "nothing on standard error");
        using JsonDocument doc = JsonDocument.Parse(run.Output);
        JsonElement flag = doc.RootElement.GetProperty("reReview");
        Check.Equal("withdraw", flag.GetProperty("function").GetString(), "function");
        Check.Equal("ensures result >= 0", flag.GetProperty("promise").GetString(), "promise");

        using CliKit clean = CliKit.Open("f43-run-json-clean");
        await CopyBankAsync(clean, cancellationToken).ConfigureAwait(false);
        ProcessResult plain = await clean.AgniAsync(cancellationToken, "run", Bank, "--json").ConfigureAwait(false);
        using JsonDocument none = JsonDocument.Parse(plain.Output);
        Check.Equal(JsonValueKind.Null, none.RootElement.GetProperty("reReview").ValueKind, "no flag without a baseline");
    }

    [Test(Smoke = true)]
    private static async Task People_can_audit_and_clear_re_review_flags(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("pending flags", Audit_lists_promises_waiting_for_re_review),
            ("empty or unusable baseline", Audit_with_nothing_waiting_no_baseline_or_a_broken_one),
            ("baseline at a directory or dangling link", Audit_and_spec_refuse_unreadable_baselines),
            ("removed approval", Audit_refuses_removed_promise),
            ("human approval to clear", Clearing_a_flag_needs_a_person_s_approval),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Audit_lists_promises_waiting_for_re_review(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-audit", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Bank).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, "a promise waits");
        Check.True(
            audit.Output.StartsWith(
                "Waiting for re-review in feedback-bank.baseline.json: 1 promise\n"
                + "  withdraw: ensures result >= 0\n"
                + "      after: " + EnsuresStop + "\n"
                + "      clear: agni contracts feedback-bank.agni --clear withdraw\n"
                + "A person reviews each promise, then clears the flags with 'agni contracts feedback-bank.agni --clear <function>'.\n",
                StringComparison.Ordinal),
            "the audit list: " + audit.Output);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "audit", Bank, "--json").ConfigureAwait(false);
        Check.Equal(1, json.ExitCode, "json exit code");
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal("waiting", doc.RootElement.GetProperty("status").GetString(), "status");
        JsonElement flag = doc.RootElement.GetProperty("reReview")[0];
        Check.Equal("withdraw", flag.GetProperty("function").GetString(), "function");
        Check.Equal(EnsuresStop, flag.GetProperty("stop").GetString(), "stop");
    }

    private static async Task Audit_and_spec_refuse_unreadable_baselines(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-baseline-directory");
        await kit.WriteAsync(Bank, "fn main() {}\n", cancellationToken).ConfigureAwait(false);
        string baseline = Path.Combine(kit.Folder, BankBaseline);
        Directory.CreateDirectory(baseline);
        await CheckUnreadableAsync().ConfigureAwait(false);
        Directory.Delete(baseline);
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(baseline, "missing.json");
            await CheckUnreadableAsync().ConfigureAwait(false);
        }

        async Task CheckUnreadableAsync()
        {
            foreach (string command in new[] { "audit", "spec" })
            {
                ProcessResult result = await kit.AgniAsync(cancellationToken, command, Bank, "--json").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Error + result.Output);
                using JsonDocument json = JsonDocument.Parse(result.Output);
                Check.Equal("AGNI3046", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            }
        }
    }

    private static async Task Audit_refuses_removed_promise(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-audit-removed", cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, Bank);
        string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Bank, text.Replace("    ensures result >= 0", "", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "audit", Bank, "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Error + result.Output);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Check.Equal("AGNI3042", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
    }

    private static async Task Audit_with_nothing_waiting_no_baseline_or_a_broken_one(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-audit-empty");
        await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult none = await kit.AgniAsync(cancellationToken, "audit", Bank).ConfigureAwait(false);
        Check.Equal(0, none.ExitCode, "no baseline");
        Check.True(
            none.Output.StartsWith(
                "feedback-bank.agni has no baseline (feedback-bank.baseline.json), so nothing is approved yet and no promise waits for re-review.\n",
                StringComparison.Ordinal),
            "no baseline: " + none.Output);
        await ApproveAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult clear = await kit.AgniAsync(cancellationToken, "audit", Bank, "--json").ConfigureAwait(false);
        Check.Equal(0, clear.ExitCode, "nothing waits");
        using (JsonDocument doc = JsonDocument.Parse(clear.Output))
        {
            Check.Equal("clear", doc.RootElement.GetProperty("status").GetString(), "status");
            Check.Equal(0, doc.RootElement.GetProperty("reReview").GetArrayLength(), "empty list");
        }

        await kit.WriteAsync(BankBaseline, "{ \"reReview\": 3 }", cancellationToken).ConfigureAwait(false);
        ProcessResult broken = await kit.AgniAsync(cancellationToken, "audit", Bank).ConfigureAwait(false);
        Check.Equal(1, broken.ExitCode, "broken baseline");
        Check.Contains("The baseline feedback-bank.baseline.json cannot be used:", broken.Error);
        Check.Contains("its \"reReview\" is not a list", broken.Error);
    }

    private static async Task Clearing_a_flag_needs_a_person_s_approval(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-clear", cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "flagged");
        ProcessResult approve = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw").ConfigureAwait(false);
        Check.Equal(0, approve.ExitCode, "approved");
        Check.Contains("  cleared re-review flag of withdraw: ensures result >= 0 (after: " + EnsuresStop + ")\n", approve.Output);
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "the approval cleared it");
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Bank).ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "nothing waits");
        Check.True(audit.Output.StartsWith("No promise of feedback-bank.agni waits for re-review.\n", StringComparison.Ordinal), "clear: " + audit.Output);
    }

    [Test]
    private static async Task Audit_help_says_only_a_person_clears_a_flag(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f43-help");
        ProcessResult help = await kit.AgniAsync(cancellationToken, "audit", "--help").ConfigureAwait(false);
        Check.Equal(0, help.ExitCode, "help");
        Check.Contains("Status: works on one .agni file; the rest is not built yet.", help.Output);
        Check.Contains("Never clear a flag yourself: only a person does, with --clear.", help.Output);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "--help").ConfigureAwait(false);
        Check.Contains("that promise is flagged for re-review in it until a person clears it with --clear <function>.", run.Output);
    }

    [Test]
    private static async Task Important_flags_require_two_fresh_names(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedBankAsync("f43-fresh-names", cancellationToken).ConfigureAwait(false);
        await MarkImportantAsync(kit, cancellationToken, "withdraw").ConfigureAwait(false);
        ProcessResult missing = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve").ConfigureAwait(false);
        Check.Contains("AGNI3102", missing.Error);
        await RecordWithdrawQualityAsync(kit, cancellationToken).ConfigureAwait(false);
        foreach (string person in new[] { "Asha", "Ben" })
        {
            ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve", "--by", person).ConfigureAwait(false);
            Check.Equal(0, approval.ExitCode, "named approval");
        }

        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "check", Bank).ConfigureAwait(false)).ExitCode, "two names accepted");
        await kit.AgniAsync(cancellationToken, "run", Bank).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", "Asha").ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", " Asha ").ConfigureAwait(false);
        Check.Equal(1, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "repeated first name keeps flag");
        await kit.AgniAsync(cancellationToken, "contracts", Bank, "--clear", "withdraw", "--by", "Ben").ConfigureAwait(false);
        Check.Equal(0, (await FlagsAsync(kit, cancellationToken).ConfigureAwait(false)).Length, "second name clears flag");
        string source = await File.ReadAllTextAsync(Path.Combine(kit.Folder, Bank), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Bank, source.Replace("ensures result >= 0", "ensures result >= 1", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult stale = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve", "--by", "Asha").ConfigureAwait(false);
        Check.Contains("AGNI3440", stale.Error);
        await RecordWithdrawQualityAsync(kit, cancellationToken).ConfigureAwait(false);
        ProcessResult fresh = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve", "--by", "Asha").ConfigureAwait(false);
        Check.Equal(0, fresh.ExitCode, fresh.Error);
        using JsonDocument doc = JsonDocument.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false));
        Check.Equal(1, doc.RootElement.GetProperty("approvals").GetProperty("withdraw").GetArrayLength(), "changed promise resets names");
    }
}
