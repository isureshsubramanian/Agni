using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class LockTests
{
    [Test(Smoke = true)]
    private static async Task An_unchanged_file_and_a_layout_only_change_pass_the_lock(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(0, Locked(Clamp, Clamp).Count, "unchanged");
        string respaced = Clamp.Replace("requires low <= high", "requires   low<=high", StringComparison.Ordinal);
        Check.Equal(0, Locked(Clamp, respaced).Count, "only the spacing changed");
        Check.Equal(0, Locked(Clamp, Clamp.Replace("return n\n", "return n + 0\n", StringComparison.Ordinal)).Count, "only the body changed");
    }

    [Test(Smoke = true)]
    private static async Task Changed_promises_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Approved, string Changed, string[] Messages)[] rows =
        [
            ("weaker ensures", "ensures result >= low and result <= high", "ensures result >= low",
                ["it was 'ensures result >= low and result <= high' and is now 'ensures result >= low'", "may guarantee less"]),
            ("stronger requires", "requires low <= high", "requires low < high", ["may ask more of every caller"]),
        ];
        foreach (var row in rows)
        {
            try
            {
                string changed = Clamp.Replace(row.Approved, row.Changed, StringComparison.Ordinal);
                Diagnostic error = Only(Locked(Clamp, changed), DiagnosticCodes.PromiseChangedSinceApproval);
                Check.Equal(row.Changed, Underlined(error), "underlined");
                foreach (string message in row.Messages)
                {
                    Check.Contains(message, error.Message);
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task A_new_requires_and_a_new_function_with_promises_need_approval(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string extra = Clamp.Replace("requires low <= high\n", "requires low <= high\n    requires n >= 0\n", StringComparison.Ordinal);
        Diagnostic error = Only(Locked(Clamp, extra), DiagnosticCodes.PromiseNotApproved);
        Check.Equal("requires n >= 0", Underlined(error), "underlined");
        IReadOnlyList<Diagnostic> added = Locked(Clamp, Clamp + "\n" + Halving);
        Check.SameItems(["AGNI3041", "AGNI3041"], added.Select(d => d.Code), "both promises of the new function");
        Check.Equal(0, Locked(Clamp, Clamp + "\nfn seven() -> Int {\n    return 7\n}\n").Count, "a new function without promises");
    }

    [Test]
    private static async Task A_removed_ensures_and_a_removed_function_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string fewer = Clamp.Replace("    ensures result >= low and result <= high\n", string.Empty, StringComparison.Ordinal);
        Diagnostic error = Only(Locked(Clamp, fewer), DiagnosticCodes.PromiseRemovedSinceApproval);
        Check.Equal("clamp", Underlined(error), "underlined");
        IReadOnlyList<Diagnostic> gone = Locked(Clamp + "\n" + Halving, Clamp);
        Check.SameItems(["AGNI3042", "AGNI3042"], gone.Select(d => d.Code), "both promises of the removed function");
        Check.Contains("because half is no longer in the file", gone[0].Message);
        Check.Equal(1, gone[0].Location.Start.Line, "reported at the start of the file");
    }

    [Test(Smoke = true)]
    private static async Task A_new_foreign_binding_and_a_raised_assumption_count_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<Diagnostic> found = Locked(Clamp, Maths + Clamp);
        Check.SameItems(["AGNI3044"], found.Select(d => d.Code), "only the binding, the raised count is its follow-on (D-193)");
        Check.Equal("fn Max(a: Int, b: Int) -> Int", Underlined(found[0]), "underlined binding");
        Check.Contains("System.Math.Max", found[0].Message);
    }

    [Test]
    private static async Task A_one_more_binding_is_refused_once_and_a_removed_binding_is_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string two = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Min(a: Int, b: Int) -> Int\n}\n\n" + Clamp;
        IReadOnlyList<Diagnostic> raised = Locked(Maths + Clamp, two);
        Check.SameItems(["AGNI3044"], raised.Select(d => d.Code), "one more binding");
        Check.Equal(0, Locked(two, Maths + Clamp).Count, "taking less on trust needs no approval");
        string changed = Maths.Replace("fn Max(a: Int, b: Int)", "fn Max(x: Int, y: Int)", StringComparison.Ordinal) + Clamp;
        Diagnostic rebound = Only(Locked(Maths + Clamp, changed), DiagnosticCodes.ForeignNotApproved);
        Check.Contains("fn Max(x: Int, y: Int) -> Int", rebound.Message);
    }

    [Test(Smoke = true)]
    private static async Task A_verdict_lower_than_the_baseline_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (Verdict approved in (Verdict[])[Verdict.Tested, Verdict.Bounded, Verdict.Proved])
        {
            string baseline = BaselineJson(Sheet(Halving, approved));
            IReadOnlyList<Diagnostic> found = LockAgainst(baseline, Halving);
            Check.SameItems(["AGNI3043", "AGNI3043"], found.Select(d => d.Code), "both promises, approved as " + Verdicts.Name(approved));
            Check.Contains($"is now Guarded, but a person approved it as {Verdicts.Name(approved)}", found[0].Message);
        }

        Check.Equal(0, LockAgainst(BaselineJson(Sheet(Halving, Verdict.Guarded)), Halving).Count, "the same verdict");
        var file = new SourceFile("f17.agni", Halving);
        ContractSheet proved = Sheet(Halving, Verdict.Proved);
        Check.Equal(0, ApprovalLock.Compare(proved, Approved(BaselineJson(Sheet(Halving))), file).Count, "a higher verdict needs no approval");
    }

    [Test]
    private static async Task A_lowered_baseline_that_contradicts_itself_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string honest = BaselineJson(Sheet(Maths + Clamp));
        (Baseline? lowered, IReadOnlyList<string> problems) = Baseline.Read(honest.Replace("\"assumptionCount\": 1", "\"assumptionCount\": 0", StringComparison.Ordinal));
        Check.True(lowered is null, "refused");
        Check.Contains("its \"assumptionCount\" is 0, but it lists 1 .NET binding taken on trust", string.Join("; ", problems));
    }

    [Test]
    private static async Task The_baseline_reader_names_every_problem_of_a_broken_file(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Contains("not valid JSON", string.Join("; ", Baseline.Read("{ \"functions\": ").Problems));
        Check.Contains("not a JSON object", string.Join("; ", Baseline.Read("[]").Problems));
        string good = BaselineJson(Sheet(Halving));
        Check.Contains("\"sheetVersion\" is not 1", string.Join("; ", Baseline.Read(good.Replace("\"sheetVersion\": 1", "\"sheetVersion\": 2", StringComparison.Ordinal)).Problems));
        Check.Contains("has no \"verdict\"", string.Join("; ", Baseline.Read(good.Replace("\"Guarded\"", "\"Maybe\"", StringComparison.Ordinal)).Problems));
        Check.Contains("has no \"kind\"", string.Join("; ", Baseline.Read(good.Replace("\"kind\": \"requires\"", "\"kind\": \"assumes\"", StringComparison.Ordinal)).Problems));
        Check.Contains("has no \"foreign\" list", string.Join("; ", Baseline.Read(good.Replace("\"foreign\"", "\"other\"", StringComparison.Ordinal)).Problems));
        Check.Contains("listed twice", string.Join("; ", Baseline.Read(BaselineJson(Sheet(Halving + "\n" + Halving))).Problems));
        Check.Equal(0, Baseline.Read(good).Problems.Count, "a good baseline");
    }

    [Test]
    private static async Task Without_a_baseline_file_the_lock_is_not_engaged(CancellationToken cancellationToken)
    {
        string folder = Agni.Tests.Foundation.Repo.NewTempFolder("f17-no-baseline");
        try
        {
            var file = new SourceFile(Path.Combine(folder, "half.agni"), Halving);
            IReadOnlyList<Diagnostic> found = await ApprovalLock.CheckAsync(Sheet(Halving), file, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, found.Count, "nothing approved yet, nothing refused");
            Check.Equal(Path.Combine(folder, "half.baseline.json"), Baseline.PathFor(file.Path), "the baseline sits next to the file");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    private static async Task A_raised_count_not_explained_by_a_new_binding_is_still_refused_as_AGNI3045(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ContractSheet sheet = Sheet(Maths + Clamp) with { ProofHoles = 1 };
        Baseline approved = Approved(BaselineJson(Sheet(Maths + Clamp)));
        IReadOnlyList<Diagnostic> found = ApprovalLock.Compare(sheet, approved, Parser.Parse(new SourceFile("f17.agni", Maths + Clamp)).File);
        Check.SameItems(["AGNI3045"], found.Select(d => d.Code), "a proof hole raises the count");
        Check.Contains("This file takes 2 things on trust, but a person approved 1.", found[0].Message);
    }

    [Test]
    private static async Task The_assumption_count_is_bindings_plus_proof_holes_plus_accepted_lower_verdicts(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ContractSheet sheet = Sheet(Maths + Clamp);
        Check.Equal(1, sheet.AssumptionCount, "one binding");
        Check.Equal(3, (sheet with { ProofHoles = 2 }).AssumptionCount, "two holes");
        Baseline proved = Approved(BaselineJson(Sheet(Maths + Clamp, Verdict.Proved)));
        ContractSheet accepted = ApprovalLock.Accept(sheet, proved);
        Check.Equal(2, accepted.AcceptedLowerCount, "both promises are now below their approved Proved");
        Check.Equal(3, accepted.AssumptionCount, "one binding and two accepted lower verdicts");
        Baseline written = Approved(BaselineJson(accepted));
        Check.Equal(3, written.AssumptionCount, "the written baseline carries the count");
        ContractSheet again = ApprovalLock.Accept(sheet, written);
        Check.Equal(2, again.AcceptedLowerCount, "the acceptance carries over while the verdict stays low");
        Check.Equal(0, ApprovalLock.Compare(sheet, written, Parser.Parse(new SourceFile("f17.agni", Maths + Clamp)).File).Count, "no error against the lowered baseline");
    }
}
