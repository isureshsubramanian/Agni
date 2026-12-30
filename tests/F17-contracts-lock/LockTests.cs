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
    private static Task Baseline_validation_and_comparison(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("promise changes", The_lock_compares_promises_with_the_baseline),
                ("verdicts and assumptions", The_lock_compares_verdicts_and_assumptions),
                ("baseline reader", The_baseline_reader_validates_the_approval_file),
            ], cancellationToken);

    private static async Task The_lock_compares_promises_with_the_baseline(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Approved, string Current, Action<IReadOnlyList<Diagnostic>> CheckDiagnostics)[] rows =
        [
            ("unchanged", Clamp, Clamp, static found => Check.Equal(0, found.Count, "unchanged")),
            ("spacing only", Clamp, Clamp.Replace("requires low <= high", "requires   low<=high", StringComparison.Ordinal),
                static found => Check.Equal(0, found.Count, "only the spacing changed")),
            ("body only", Clamp, Clamp.Replace("return n\n", "return n + 0\n", StringComparison.Ordinal),
                static found => Check.Equal(0, found.Count, "only the body changed")),
            ("weaker ensures", Clamp, Clamp.Replace("ensures result >= low and result <= high", "ensures result >= low", StringComparison.Ordinal),
                static found => CheckChanged(found, "ensures result >= low",
                    ["it was 'ensures result >= low and result <= high' and is now 'ensures result >= low'", "may guarantee less"])),
            ("stronger requires", Clamp, Clamp.Replace("requires low <= high", "requires low < high", StringComparison.Ordinal),
                static found => CheckChanged(found, "requires low < high", ["may ask more of every caller"])),
            ("extra requires", Clamp, Clamp.Replace("requires low <= high\n", "requires low <= high\n    requires n >= 0\n", StringComparison.Ordinal),
                static found => Check.Equal("requires n >= 0", Underlined(Only(found, DiagnosticCodes.PromiseNotApproved)), "underlined")),
            ("new function with promises", Clamp, Clamp + "\n" + Halving,
                static found => Check.SameItems(["AGNI3041", "AGNI3041"], found.Select(d => d.Code), "both promises of the new function")),
            ("new function without promises", Clamp, Clamp + "\nfn seven() -> Int {\n    return 7\n}\n",
                static found => Check.Equal(0, found.Count, "a new function without promises")),
            ("removed ensures", Clamp, Clamp.Replace("    ensures result >= low and result <= high\n", string.Empty, StringComparison.Ordinal),
                static found => Check.Equal("clamp", Underlined(Only(found, DiagnosticCodes.PromiseRemovedSinceApproval)), "underlined")),
            ("removed function", Clamp + "\n" + Halving, Clamp, static found =>
            {
                Check.SameItems(["AGNI3042", "AGNI3042"], found.Select(d => d.Code), "both promises of the removed function");
                Check.Contains("because half is no longer in the file", found[0].Message);
                Check.Equal(1, found[0].Location.Start.Line, "reported at the start of the file");
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckDiagnostics(Locked(row.Approved, row.Current));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }

        string folder = Agni.Tests.Foundation.Repo.NewTempFolder("f17-no-baseline");
        try
        {
            var file = new SourceFile(Path.Combine(folder, "half.agni"), Halving);
            IReadOnlyList<Diagnostic> found = await ApprovalLock.CheckAsync(Sheet(Halving), file, cancellationToken).ConfigureAwait(false);
            Check.Equal(0, found.Count, "no baseline: nothing approved yet, nothing refused");
            Check.Equal(Path.Combine(folder, "half.baseline.json"), Baseline.PathFor(file.Path), "no baseline: the baseline sits next to the file");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static void CheckChanged(IReadOnlyList<Diagnostic> found, string changed, string[] messages)
        {
            Diagnostic error = Only(found, DiagnosticCodes.PromiseChangedSinceApproval);
            Check.Equal(changed, Underlined(error), "underlined");
            foreach (string message in messages)
            {
                Check.Contains(message, error.Message);
            }
        }
    }

    private static async Task The_lock_compares_verdicts_and_assumptions(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("first foreign binding", static async rowToken =>
            {
                await Task.Yield();
                IReadOnlyList<Diagnostic> found = Locked(Clamp, Maths + Clamp);
                Check.SameItems(["AGNI3044"], found.Select(d => d.Code), "only the binding, the raised count is its follow-on (D-193)");
                Check.Equal("fn Max(a: Int, b: Int) -> Int", Underlined(found[0]), "underlined binding");
                Check.Contains("System.Math.Max", found[0].Message);
            }),
            ("added, removed, and changed bindings", static async rowToken =>
            {
                await Task.Yield();
                string two = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Min(a: Int, b: Int) -> Int\n}\n\n" + Clamp;
                IReadOnlyList<Diagnostic> raised = Locked(Maths + Clamp, two);
                Check.SameItems(["AGNI3044"], raised.Select(d => d.Code), "one more binding");
                Check.Equal(0, Locked(two, Maths + Clamp).Count, "taking less on trust needs no approval");
                string changed = Maths.Replace("fn Max(a: Int, b: Int)", "fn Max(x: Int, y: Int)", StringComparison.Ordinal) + Clamp;
                Diagnostic rebound = Only(Locked(Maths + Clamp, changed), DiagnosticCodes.ForeignNotApproved);
                Check.Contains("fn Max(x: Int, y: Int) -> Int", rebound.Message);
            }),
            ("verdict changes", static async rowToken =>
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
            }),
            ("raised assumption count", static async rowToken =>
            {
                await Task.Yield();
                ContractSheet sheet = Sheet(Maths + Clamp) with { ProofHoles = 1 };
                Baseline approved = Approved(BaselineJson(Sheet(Maths + Clamp)));
                IReadOnlyList<Diagnostic> found = ApprovalLock.Compare(sheet, approved, Parser.Parse(new SourceFile("f17.agni", Maths + Clamp)).File);
                Check.SameItems(["AGNI3045"], found.Select(d => d.Code), "a proof hole raises the count");
                Check.Contains("This file takes 2 things on trust, but a person approved 1.", found[0].Message);
            }),
            ("accepted lower verdicts and assumption count", static async rowToken =>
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
            }),
            ("preview counts only previously accepted lower verdicts still in effect", static rowToken =>
            {
                rowToken.ThrowIfCancellationRequested();
                ContractSheet guarded = Sheet(Clamp);
                ContractSheet proved = Sheet(Clamp, Verdict.Proved);
                Baseline original = Approved(BaselineJson(proved));
                Baseline lowered = Approved(BaselineJson(ApprovalLock.Accept(guarded, original)));
                Check.Equal(0, BaselineChanges.Review(guarded, lowered).Count, "an unchanged approval still counts both lower verdicts");
                Check.Equal("assumption count: 2 before, 0 now", BaselineChanges.Review(proved, lowered).Single().Description);
                var pending = BaselineChanges.Review(guarded, original);
                Check.Equal(2, pending.Count, "a preview reports both drops without counting them as accepted");
                Check.True(pending.All(static change => change.Description.StartsWith("lower verdict reported", StringComparison.Ordinal)),
                    "both lower verdicts await approval");
                return Task.CompletedTask;
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task The_baseline_reader_validates_the_approval_file(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("contradictory count", static async rowToken =>
            {
                await Task.Yield();
                string honest = BaselineJson(Sheet(Maths + Clamp));
                (Baseline? lowered, IReadOnlyList<string> problems) = Baseline.Read(honest.Replace("\"assumptionCount\": 1", "\"assumptionCount\": 0", StringComparison.Ordinal));
                Check.True(lowered is null, "refused");
                Check.Contains("its \"assumptionCount\" is 0, but it lists 1 .NET binding taken on trust", string.Join("; ", problems));
            }),
            ("baseline format and fields", static async rowToken =>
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
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

}
