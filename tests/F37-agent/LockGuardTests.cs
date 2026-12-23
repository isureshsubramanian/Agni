using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Agent;

internal static class LockGuardTests
{
    private const string Types =
        "type Percent = Int where value >= 0 and value <= 100\n\nfn discount(rate: Percent) -> Int {\n    return 100 - rate\n}\n";

    private const string Keeper = "keeper Stock {\n    var on_hand: Int\n    invariant on_hand >= 0\n}\n";

    [Test]
    private static Task Lock_guard_refuses_locked_changes_and_passes_harmless_ones(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("weakened ensures", Weakened_ensures),
                ("stronger requires", Stronger_requires),
                ("new binding", New_binding),
                ("lowered verdict", Lowered_verdict),
                ("lowered verdict the baseline already allows", static async rowToken =>
                {
                    await Task.Yield();
                    var file = new SourceFile("f17.agni", Halving);
                    LockGuardResult allowed = LockGuard.Check(Sheet(Halving, Verdict.Proved), Sheet(Halving, Verdict.Tested), file, Approved(BaselineJson(Sheet(Halving, Verdict.Tested))));
                    Check.True(!allowed.Reasons.Any(static d => d.Code == DiagnosticCodes.VerdictLowered.Code), "the approved baseline already holds the lower verdict");
                    string changes = string.Join("\n", allowed.Changes);
                    Check.Contains("lower verdict allowed for half", changes);
                    Check.DoesNotContain("refused", changes);
                }),
                ("raised assumption count", Raised_assumption_count),
                ("type rule change", Type_rule_change),
                ("harmless change passes", Harmless_change_passes),
            ], cancellationToken);

    private static Baseline ApprovedChecked(string source) => Approved(BaselineJson(CheckedSheet(source)));

    private static void Refused(LockGuardResult result, DiagnosticCodeInfo code, string message, string change)
    {
        Check.True(result.Refused, "the guard refuses the change");
        Check.Equal(code.Code, string.Join(", ", result.Reasons.Select(static d => d.Code)), "the reason codes");
        Check.Contains(message, result.Reasons[0].Message);
        if (change.Length > 0)
        {
            Check.Contains(change, string.Join("\n", result.Changes));
        }
    }

    private static async Task Weakened_ensures(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string weaker = Clamp.Replace("ensures result >= low and result <= high", "ensures result >= low", StringComparison.Ordinal);
        const string Change = "changed promise of clamp: was 'ensures result >= low and result <= high', now 'ensures result >= low'";
        Refused(LockGuard.Check(Clamp, weaker, ApprovedChecked(Clamp)), DiagnosticCodes.PromiseChangedSinceApproval, "may guarantee less", Change);
        Refused(LockGuard.Check(Clamp, weaker, null), DiagnosticCodes.PromiseChangedSinceApproval, "may guarantee less", Change);
        string reordered = Clamp.Replace("    requires low <= high\n", "    requires low <= high\n    requires n >= 0\n", StringComparison.Ordinal);
        string swapped = Clamp.Replace("    requires low <= high\n", "    requires n >= 0\n    requires low <= high\n", StringComparison.Ordinal);
        Refused(LockGuard.Check(reordered, swapped, null), DiagnosticCodes.PromiseChangedSinceApproval, "The order of the requires promises of clamp changed",
            "changed order of requires promises of clamp");
    }

    private static async Task Stronger_requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string stronger = Clamp.Replace("requires low <= high", "requires low < high", StringComparison.Ordinal);
        Refused(LockGuard.Check(Clamp, stronger, ApprovedChecked(Clamp)), DiagnosticCodes.PromiseChangedSinceApproval, "may ask more of every caller",
            "changed promise of clamp: was 'requires low <= high', now 'requires low < high'");
    }

    private static async Task New_binding(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Refused(LockGuard.Check(Clamp, Maths + Clamp, ApprovedChecked(Clamp)), DiagnosticCodes.ForeignNotApproved, "System.Math.Max",
            "added .NET binding System.Math.Max: fn Max(a: Int, b: Int) -> Int");
    }

    private static async Task Lowered_verdict(CancellationToken cancellationToken)
    {
        await Task.Yield();
        LockGuardResult found = LockGuard.Check(Halving, Halving, Approved(BaselineJson(Sheet(Halving, Verdict.Proved))));
        Check.SameItems(["AGNI3043", "AGNI3043"], found.Reasons.Select(static d => d.Code), "both promises approved as Proved");
        Check.Contains("is now Guarded, but a person approved it as Proved", found.Reasons[0].Message);
        var file = new SourceFile("f17.agni", Halving);
        LockGuardResult sheets = LockGuard.Check(Sheet(Halving, Verdict.Proved), Sheet(Halving, Verdict.Tested), file, null);
        Check.SameItems(["AGNI3043", "AGNI3043"], sheets.Reasons.Select(static d => d.Code), "the text before the change stands in when there is no baseline");
        Check.Contains("lower verdict refused for half", string.Join("\n", sheets.Changes));
        Check.True(!LockGuard.Check(Sheet(Halving, Verdict.Tested), Sheet(Halving, Verdict.Proved), file, null).Refused, "a higher verdict passes");
    }

    private static async Task Raised_assumption_count(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("f17.agni", Maths + Clamp);
        ContractSheet before = Sheet(Maths + Clamp);
        LockGuardResult found = LockGuard.Check(before, before with { ProofHoles = 1 }, file, Approved(BaselineJson(before)));
        Refused(found, DiagnosticCodes.AssumptionCountRaised, "This file takes 2 things on trust, but a person approved 1.", "assumption count: 1 before, 2 now");
    }

    private static async Task Type_rule_change(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string narrower = Types.Replace("value <= 100", "value <= 99", StringComparison.Ordinal);
        Refused(LockGuard.Check(Types, narrower, ApprovedChecked(Types)), DiagnosticCodes.PromiseChangedSinceApproval, "The type rule of Percent changed",
            "changed type rule of Percent");
        string keeper = Keeper.Replace("on_hand >= 0", "on_hand >= 1", StringComparison.Ordinal);
        Refused(LockGuard.Check(Keeper, keeper, null), DiagnosticCodes.PromiseChangedSinceApproval, "The keeper rule of Stock changed",
            "changed keeper rule of Stock: was 'invariant on_hand >= 0', now 'invariant on_hand >= 1'");
    }

    private static async Task Harmless_change_passes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string harmless = (Note + " Clamped again.\n" + Clamp)
            .Replace("requires low <= high", "requires   low<=high", StringComparison.Ordinal)
            .Replace("return n\n", "return n + 0\n", StringComparison.Ordinal);
        foreach (Baseline? baseline in (Baseline?[])[ApprovedChecked(Clamp), null])
        {
            LockGuardResult found = LockGuard.Check(Clamp, harmless, baseline);
            Check.True(!found.Refused, "spacing, a comment and a body change pass: " + string.Join("; ", found.Reasons.Select(static d => d.Message)));
            Check.Equal(0, found.Changes.Count, "no locked item changed");
        }

        string typesBody = Types.Replace("return 100 - rate", "return 100 - rate + 0", StringComparison.Ordinal);
        Check.True(!LockGuard.Check(Types, typesBody, ApprovedChecked(Types)).Refused, "a body change beside a type rule passes");
        LockGuardResult broken = LockGuard.Check(Clamp, Clamp.Replace("return n\n", "return n +\n", StringComparison.Ordinal), null);
        Check.True(broken.Refused && broken.Reasons.All(static d => d.Severity == Severity.Error), "a text that does not check is refused with its errors");
    }
}
