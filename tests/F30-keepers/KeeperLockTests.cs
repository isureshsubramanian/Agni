using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Keepers;

internal static class KeeperLockTests
{
    private const string Lower = "    invariant on_hand >= 0\n";
    private const string Upper = "    invariant on_hand <= 1000\n";
    private const string Positive = "fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\n";
    private const string CallsPositive = "    invariant positive(on_hand)\n";

    [Test(Smoke = true)]
    private static Task Sheet_shows_keeper_rules(CancellationToken cancellationToken)
    {
        (string Source, string Summary, string Section, string[] Names)[] rows =
        [
            (Stock(Lower), "0 unused type rules, 1 keeper rule, 0 .NET bindings.",
                "\nkeeper Stock\n   invariant on_hand >= 0\n   Reading. on_hand is at least 0\n", ["Stock"]),
            ("type Level = Int where value >= 0\n\n" + Stock(Lower + Upper)
                + "\nkeeper Alert {\n    var active: Bool\n    invariant not active\n}\n",
                "1 unused type rule, 3 keeper rules, 0 .NET bindings.",
                "\nkeeper Stock\n   invariant on_hand >= 0\n   Reading. on_hand is at least 0\n"
                + "   invariant on_hand <= 1000\n   Reading. on_hand is at most 1,000\n"
                + "\nkeeper Alert\n   invariant not active\n   Reading. it is not true that active\n",
                ["Stock", "Stock", "Alert"]),
            (Positive + Stock(CallsPositive), "0 unused type rules, 1 keeper rule, 0 .NET bindings.",
                "\nkeeper Stock\n   invariant positive(on_hand)\n   Reading. positive(on_hand)\n     Calls: positive\n", ["Stock"]),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ContractSheet sheet = CheckedSheet(row.Source);
            string output = SheetOutput.Text(sheet);
            Check.Contains(row.Summary, output.Split('\n')[0]);
            Check.Contains(row.Section, output);
            Baseline baseline = Approved(BaselineJson(sheet));
            Check.Equal(string.Join(", ", row.Names), string.Join(", ", baseline.KeeperRules.Select(rule => rule.Name)), "keeper names in baseline order");
            Check.True(baseline.KeeperRules.All(rule => rule.Key is { Length: > 0 }), "the baseline records rule keys");
        }

        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Lock_keeper_rules(CancellationToken cancellationToken)
    {
        string twoRules = Stock(Lower + Upper);
        string oneRule = Stock(Upper);
        string changedRule = Stock("    invariant on_hand >= 1\n" + Upper);
        (string Before, string Now, DiagnosticCodeInfo Code, string Message, string Change)[] rows =
        [
            (twoRules, changedRule, DiagnosticCodes.PromiseChangedSinceApproval, "The keeper rule of Stock changed",
                "changed keeper rule of Stock: was 'invariant on_hand >= 0', now 'invariant on_hand >= 1'"),
            (oneRule, twoRules, DiagnosticCodes.PromiseNotApproved, "The keeper rule of Stock (on_hand is at least 0) is not approved",
                "added keeper rule of Stock: on_hand is at least 0"),
            (twoRules, oneRule, DiagnosticCodes.PromiseRemovedSinceApproval, "The approved keeper rule of Stock ('invariant on_hand >= 0') is gone",
                "removed keeper rule of Stock: invariant on_hand >= 0"),
            (Stock(string.Empty), Stock(Lower), DiagnosticCodes.PromiseNotApproved, "The keeper rule of Stock (on_hand is at least 0) is not approved",
                "added keeper rule of Stock: on_hand is at least 0"),
            (Stock(Lower), string.Empty, DiagnosticCodes.PromiseRemovedSinceApproval, "The approved keeper rule of Stock ('invariant on_hand >= 0') is gone",
                "removed keeper rule of Stock: invariant on_hand >= 0"),
            (Positive + Stock(CallsPositive), Positive.Replace("> 0", ">= 0", StringComparison.Ordinal) + Stock(CallsPositive),
                DiagnosticCodes.PromiseChangedSinceApproval, "The keeper rule of Stock calls positive, which changed",
                "changed helper positive called by keeper rule of Stock"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic diagnostic = Only(CheckedLocked(row.Before, row.Now), row.Code);
            Check.Contains(row.Message, diagnostic.Message);
            Baseline old = Approved(BaselineJson(CheckedSheet(row.Before)));
            Check.SameItems([row.Change], BaselineChanges.Describe(CheckedSheet(row.Now), old), "approval summary");
            Check.Equal(0, CheckedLocked(row.Now, row.Now).Count, "the approved file passes");
        }

        Check.Equal(0, CheckedLocked(twoRules, Stock(Lower.Replace(" >= ", ">=", StringComparison.Ordinal) + Upper)).Count, "formatting preserves approvals");
        return Task.CompletedTask;
    }

    private static string Stock(string rules) => "keeper Stock {\n    var on_hand: Int\n" + rules + "}\n";
}
