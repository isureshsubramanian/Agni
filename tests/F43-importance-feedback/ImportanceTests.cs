using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;
using static Agni.Tests.ImportanceFeedback.FeedbackKit;

namespace Agni.Tests.ImportanceFeedback;

internal static class ImportanceTests
{
    private const string Flag =
        "\"reReview\": [ { \"function\": \"withdraw\", \"promise\": \"ensures result >= 0\", \"stop\": \"" + EnsuresStop + "\" } ]";

    private static IReadOnlyList<Diagnostic> LockBank(string extra)
    {
        string source = File.ReadAllText(FeedbackKit.SamplePath(Bank));
        var file = new SourceFile(Bank, source);
        return ApprovalLock.Compare(SheetBuilder.Build(Parser.Parse(file)), Approved(BankBaselineJson(extra)), file);
    }

    private static void Unusable(string extra, string problem)
    {
        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(BankBaselineJson(extra));
        Check.True(baseline is null, "the baseline is refused: " + extra);
        Check.Contains(problem, string.Join("; ", problems));
    }

    [Test(Smoke = true)]
    private static async Task The_baseline_reads_the_important_list_and_the_re_review_flags(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson("\"important\": [\"withdraw\", \"deposit\"],\n" + Flag));
        Check.SameItems(["withdraw", "deposit"], [.. baseline.Important], "important functions");
        Check.Equal(1, baseline.Flags.Count, "one flag");
        Check.Equal(new ReReviewFlag("withdraw", "ensures result >= 0", EnsuresStop), baseline.Flags[0], "the flag");
        Baseline plain = Approved(BankBaselineJson(string.Empty));
        Check.Equal(0, plain.Important.Count + plain.Flags.Count, "a baseline without them has none");
    }

    [Test]
    private static async Task A_malformed_important_list_makes_the_baseline_unusable(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Unusable("\"important\": \"withdraw\"", "its \"important\" is not a list of function names");
        Unusable("\"important\": [7]", "an entry of \"important\" is not a function name");
        Unusable("\"important\": [\"\"]", "an entry of \"important\" is not a function name");
        Unusable("\"important\": [\"withdraw\", \"withdraw\"]", "the function withdraw is listed as important twice");
    }

    [Test]
    private static async Task A_malformed_re_review_flag_makes_the_baseline_unusable(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Unusable("\"reReview\": {}", "its \"reReview\" is not a list");
        Unusable("\"reReview\": [ { \"function\": \"withdraw\" } ]", "an entry of \"reReview\" has no \"function\", \"promise\" and \"stop\"");
    }

    [Test(Smoke = true)]
    private static async Task The_lock_refuses_an_important_function_with_one_approval(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic diagnostic = Only(LockBank("\"important\": [\"withdraw\"]"), DiagnosticCodes.ImportantNeedsTwoApprovals);
        Check.Equal(Severity.Error, diagnostic.Severity, "an error");
        Check.Equal("withdraw", Underlined(diagnostic), "points at the function name");
        Check.Contains("withdraw is listed as important in feedback-bank.baseline.json and has 0 approval names.", diagnostic.Message);
    }

    [Test]
    private static async Task Each_important_function_is_refused_on_its_own(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<Diagnostic> diagnostics = LockBank("\"important\": [\"deposit\", \"withdraw\"]");
        Check.Equal("AGNI3100, AGNI3100", string.Join(", ", diagnostics.Select(static d => d.Code)), "one refusal each");
        Check.SameItems(["withdraw", "deposit"], [.. diagnostics.Select(Underlined)], "both names");
    }

    [Test]
    private static async Task An_important_name_with_no_function_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic diagnostic = Only(LockBank("\"important\": [\"transfer\"]"), DiagnosticCodes.ImportantFunctionUnknown);
        Check.Equal(0, diagnostic.Location.Span.Start, "at the start of the file");
        Check.Contains("feedback-bank.baseline.json lists transfer as important, but this file has no function transfer.", diagnostic.Message);
    }

    [Test]
    private static async Task A_re_review_flag_alone_does_not_refuse_the_file(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, LockBank(Flag).Count, "a flag waits in the audit; it does not stop check, build or run");
    }

    [Test(Smoke = true)]
    private static async Task A_stop_line_of_a_broken_promise_names_the_promise_to_flag(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson(string.Empty));
        Check.Equal(new ReReviewFlag("withdraw", "ensures result >= 0", EnsuresStop), Importance.FlagFor(EnsuresStop, baseline), "a broken ensures");
        const string Requires = "Agni stopped the program: the caller broke the promise requires amount > 0 of deposit at main.agni:12:15";
        Check.Equal(new ReReviewFlag("deposit", "requires amount > 0", Requires), Importance.FlagFor(Requires, baseline), "a broken requires flags the promise of the function called");
    }

    [Test]
    private static async Task Other_stops_flag_nothing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Baseline baseline = Approved(BankBaselineJson(string.Empty));
        string[] lines =
        [
            "Agni stopped the program: whole-number overflow in balance - amount at feedback-bank.agni:6:12",
            "Agni stopped the program: assert failed in total > 0 at main.agni:9:5",
            "Agni stopped the program: withdraw broke its promise ensures result > 0 at main.agni:6:5",
            "Agni stopped the program: deposit broke its promise ensures result >= 0 at main.agni:6:5",
            "withdraw broke its promise ensures result >= 0 at main.agni:6:5",
            "Agni stopped the program: withdraw broke its promise ensures result >= 0",
        ];
        foreach (string line in lines)
        {
            Check.True(Importance.FlagFor(line, baseline) is null, "no flag for: " + line);
        }
    }

    [Test]
    private static async Task The_last_stop_line_is_found_among_other_output(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string error = "a warning\r\n" + EnsuresStop + "\r\nlater text\n";
        Check.Equal(EnsuresStop, Importance.LastStopLine(error), "the stop line");
        Check.True(Importance.LastStopLine("nothing stopped\n") is null, "no stop line");
    }

    [Test]
    private static async Task The_codes_are_documented_in_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("AGNI3100", DiagnosticCodes.ImportantNeedsTwoApprovals.Code, "two approvals");
        Check.Equal("AGNI3101", DiagnosticCodes.ImportantFunctionUnknown.Code, "unknown function");
        Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "the code list stays valid");
        Check.Contains("two different names", DiagnosticCodes.ImportantNeedsTwoApprovals.Explanation);
    }
    [Test]
    private static async Task One_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(1, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Two_names(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Ben\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Duplicate_names(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(1, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Asha\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Case_matters(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"asha\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Trimmed_duplicates(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(1, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\" Asha \",\"Asha\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Three_names(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, LockBank("\"important\": [\"withdraw\"], \"approvals\": {\"withdraw\": [\"Asha\",\"Ben\",\"Chen\"]}").Count, "approval count");
    }

    [Test]
    private static async Task Empty_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(false, NamedApprovals.Valid(""), "name validation");
    }

    [Test]
    private static async Task Blank_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(false, NamedApprovals.Valid(" "), "name validation");
    }

    [Test]
    private static async Task Control_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(false, NamedApprovals.Valid("A\nB"), "name validation");
    }

    [Test]
    private static async Task Long_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(false, NamedApprovals.Valid("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), "name validation");
    }

    [Test]
    private static async Task Maximum_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(true, NamedApprovals.Valid("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), "name validation");
    }

    [Test]
    private static async Task Trimmed_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(true, NamedApprovals.Valid(" Asha "), "name validation");
    }

}
