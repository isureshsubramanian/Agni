using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class BrokenTests
{
    [Test(Smoke = true)]
    private static Task Broken_promise_inputs(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("removed requires", Removing_a_requires_line_reports_the_design_example),
                ("ensures boundary", A_wrong_ensures_is_broken_at_the_boundary),
                ("replayed ensures inputs", Broken_ensures_report_the_replayed_inputs),
                ("caller and inputs", A_call_that_breaks_a_requires_names_the_caller_and_its_inputs),
            ],
            cancellationToken);

    private static async Task Removing_a_requires_line_reports_the_design_example(CancellationToken cancellationToken)
    {
        const string Guarded = "fn square(quantity: Int) -> Int\n    requires quantity >= 0\n    requires quantity <= 3037000499\n{\n    return quantity * quantity\n}\n";
        VerificationReport kept = await VerifyAsync(Guarded, cancellationToken).ConfigureAwait(false);
        NoneBroken(kept);
        VerificationReport removed = await VerifyAsync(Guarded.Replace("    requires quantity <= 3037000499\n", string.Empty, StringComparison.Ordinal), cancellationToken)
            .ConfigureAwait(false);
        OverflowVerdict overflow = OverflowIsBroken(removed, "square", "quantity = 3037000500");
        Check.Equal("Agni stopped the program: whole-number overflow in 3037000500 * 3037000500 at f20.agni:4:21", overflow.Counterexample!.Stop, "the stop seen when it was run");
    }

    private static async Task A_wrong_ensures_is_broken_at_the_boundary(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn less(amount: Int) -> Int\n    requires amount > 0 and amount < 100\n    ensures result > amount\n    ensures result >= 0\n{\n    return amount - 1\n}\n",
            cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "less", "ensures result > amount", "amount = 1");
        Check.Equal("Agni stopped the program: less broke its promise ensures result > amount at f20.agni:6:5", verdict.Counterexample!.Stop, "stop");
        Check.Contains("at the return on line 6, column 5 it fails when run with amount = 1", verdict.Reason);
        Proved.ProvedKit.IsProved(report, "less", "ensures result >= 0");
    }

    private static async Task Broken_ensures_report_the_replayed_inputs(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Inputs, string? StopFragment)[] cases =
        [
            ("strict lower bound",
                "fn fee(amount: Int) -> Int\n    requires amount > 1_000_000 and amount < 2_000_000\n    ensures result < 1_000_000\n{\n    return amount\n}\n",
                "fee", "ensures result < 1_000_000", "amount = 1000001", null),
            ("branch with two inputs",
                "fn step(up: Bool, n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result <= 10\n{\n    if up {\n        return n + 1\n    }\n    return n\n}\n",
                "step", "ensures result <= 10", "up = true, n = 10", "at f20.agni:6:9"),
            ("record",
                "record Line {\n    quantity: Int\n    cents: Int\n}\n\nfn line_total(line: Line) -> Int\n    requires line.quantity >= 0 and line.quantity <= 10\n    requires line.cents >= 0 and line.cents <= 1000\n    ensures result <= 1000\n{\n    return line.quantity + line.cents\n}\n",
                "line_total", "ensures result <= 1000", "line = Line(quantity: 1, cents: 1000)", null),
            ("choice",
                "choice Discount {\n    NoDiscount\n    Fixed(cents: Int)\n}\n\nfn discount_cents(discount: Discount, price: Int) -> Int\n    requires price >= 0 and price <= 1_000_000\n    ensures result >= 0\n{\n    match discount {\n        NoDiscount => return 0\n        Fixed(cents) => return cents\n    }\n}\n",
                "discount_cents", "ensures result >= 0", "discount = Fixed(cents: -1), price = 0", null),
            ("range-typed choice case field",
                "type Cents = Int where value >= 0 and value <= 10000000\n\ntype Percent = Int where value >= 0 and value <= 100\n\nchoice Discount {\n    NoDiscount\n    PercentOff(percent: Percent)\n    AmountOff(cents: Cents)\n}\n\n"
                    + "fn discount_amount(amount: Int, discount: Discount) -> Int\n    requires amount >= 0\n    ensures result >= 0 and result <= amount\n{\n    return match discount {\n        NoDiscount => 0\n        PercentOff(p) => amount * p / 100\n        AmountOff(c) => c\n    }\n}\n",
                "discount_amount", "ensures result >= 0 and result <= amount", "amount = 0, discount = AmountOff(cents: 1)", "discount_amount broke its promise"),
            ("byte",
                "fn small(b: Byte) -> Int\n    ensures result < 200\n{\n    return b.to_int()\n}\n",
                "small", "ensures result < 200", "b = 200", null),
            ("mutable parameter",
                "fn keep(mut total: Int)\n    requires total >= 0 and total <= 100\n    ensures total > 0\n{\n    total = total + 0\n}\n",
                "keep", "ensures total > 0", "total = 0", null),
            ("exact callee promise",
                "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n + n\n{\n    return n + n\n}\n\nfn grow(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result > n\n{\n    return twice(n)\n}\n",
                "grow", "ensures result > n", "n = 0", null),
            ("async fn with a parallel block",
                "fn total(xs: List<Int>) -> Int\n    ensures result >= 0\n{\n    var sum = 0\n    for x in xs {\n        if x > 0 {\n            sum += 1\n        }\n    }\n\n    return sum\n}\n\nfn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\nasync fn both(xs: List<Int>) -> Int\n    ensures result == total(xs) + count(xs) + 1\n{\n    let (a, b) = await parallel { total(xs), count(xs) }\n    return a + b\n}\n",
                "both", "ensures result == total(xs) + count(xs) + 1", "xs = []", "both broke its promise"),
            ("async fn calling an async fn",
                "async fn inner(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n + n\n{\n    return n + n\n}\n\nasync fn outer(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result > n * 2\n{\n    let a = await inner(n)\n    return a\n}\n",
                "outer", "ensures result > n * 2", "n = 0", "outer broke its promise"),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                PromiseVerdict verdict = IsBroken(report, row.Function, row.Promise, row.Inputs);
                if (row.StopFragment is string stop)
                {
                    Check.Contains(stop, verdict.Counterexample!.Stop);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_call_that_breaks_a_requires_names_the_caller_and_its_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn withdraw(balance: Int, amount: Int) -> Int\n    requires amount > 0\n    requires amount <= balance\n{\n    return balance - amount\n}\n\nfn pay(balance: Int) -> Int\n    requires balance >= 0 and balance <= 1000\n{\n    return withdraw(balance, 5)\n}\n",
            cancellationToken).ConfigureAwait(false);
        Proved.ProvedKit.IsProved(report, "withdraw", "requires amount > 0");
        PromiseVerdict verdict = IsBroken(report, "withdraw", "requires amount <= balance", "balance = 0");
        Check.Equal("pay", verdict.Counterexample!.Function, "the inputs are those of the caller");
        Check.Equal("Agni stopped the program: the caller broke the promise requires amount <= balance of withdraw at f20.agni:11:12", verdict.Counterexample.Stop, "stop");
        Check.Contains("the call on line 11, column 12 in pay fails when run with balance = 0", verdict.Reason);
    }

    [Test(Smoke = true)]
    private static async Task Integer_operations_replay_overflow(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Inputs, int? ProvedSafeCount)[] cases =
        [
            ("addition",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n",
                "add", "a = -1, b = -9223372036854775808", 0),
            ("subtraction",
                "fn before(n: Int) -> Int\n    requires n <= 0\n{\n    return n - 1\n}\n",
                "before", "n = -9223372036854775808", null),
            ("negation",
                "fn flip(n: Int) -> Int {\n    return -n\n}\n",
                "flip", "n = -9223372036854775808", null),
            ("division",
                "fn halve(n: Int, d: Int) -> Int\n    requires d == -1\n{\n    return n / d\n}\n",
                "halve", "n = -9223372036854775808, d = -1", null),
            ("multiplication",
                "fn cents(euros: Int) -> Int\n    requires euros >= 0\n{\n    return euros * 100\n}\n",
                "cents", "euros = 92233720368547759", null),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await VerifyAsync(row.Source, cancellationToken).ConfigureAwait(false);
                OverflowIsBroken(report, row.Function, row.Inputs);
                if (row.ProvedSafeCount is int count)
                {
                    Check.Equal(count, report.ProvedSafe.Count, "a broken overflow check stays in the program");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }
}
