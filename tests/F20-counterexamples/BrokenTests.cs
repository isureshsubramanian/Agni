using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class BrokenTests
{
    [Test(Smoke = true)]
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

    [Test(Smoke = true)]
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

    [Test]
    private static async Task A_lower_bound_gives_the_first_value_past_it(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn fee(amount: Int) -> Int\n    requires amount > 1_000_000 and amount < 2_000_000\n    ensures result < 1_000_000\n{\n    return amount\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "fee", "ensures result < 1_000_000", "amount = 1000001");
    }

    [Test]
    private static async Task A_broken_ensures_on_one_branch_names_both_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn step(up: Bool, n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result <= 10\n{\n    if up {\n        return n + 1\n    }\n    return n\n}\n",
            cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = IsBroken(report, "step", "ensures result <= 10", "up = true, n = 10");
        Check.Contains("at f20.agni:6:9", verdict.Counterexample!.Stop);
    }

    [Test]
    private static async Task A_record_input_is_written_as_an_Agni_value(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "record Line {\n    quantity: Int\n    cents: Int\n}\n\nfn line_total(line: Line) -> Int\n    requires line.quantity >= 0 and line.quantity <= 10\n    requires line.cents >= 0 and line.cents <= 1000\n    ensures result <= 1000\n{\n    return line.quantity + line.cents\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "line_total", "ensures result <= 1000", "line = Line(quantity: 1, cents: 1000)");
    }

    [Test]
    private static async Task A_choice_input_names_its_case(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "choice Discount {\n    NoDiscount\n    Fixed(cents: Int)\n}\n\nfn discount_cents(discount: Discount, price: Int) -> Int\n    requires price >= 0 and price <= 1_000_000\n    ensures result >= 0\n{\n    match discount {\n        NoDiscount => return 0\n        Fixed(cents) => return cents\n    }\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "discount_cents", "ensures result >= 0", "discount = Fixed(cents: -1), price = 0");
    }

    [Test]
    private static async Task A_byte_input_stays_within_0_to_255(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn small(b: Byte) -> Int\n    ensures result < 200\n{\n    return b.to_int()\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "small", "ensures result < 200", "b = 200");
    }

    [Test]
    private static async Task A_mut_parameter_is_broken_by_its_starting_value(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn keep(mut total: Int)\n    requires total >= 0 and total <= 100\n    ensures total > 0\n{\n    total = total + 0\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "keep", "ensures total > 0", "total = 0");
    }

    [Test]
    private static async Task A_call_judged_by_an_exact_promise_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n + n\n{\n    return n + n\n}\n\nfn grow(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result > n\n{\n    return twice(n)\n}\n",
            cancellationToken).ConfigureAwait(false);
        IsBroken(report, "grow", "ensures result > n", "n = 0");
    }

    [Test(Smoke = true)]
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

    [Test]
    private static async Task Addition_overflow_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync("fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowIsBroken(report, "add", "a = -1, b = -9223372036854775808");
        Check.Equal(0, report.ProvedSafe.Count, "a broken overflow check stays in the program");
    }

    [Test]
    private static async Task Subtraction_overflow_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn before(n: Int) -> Int\n    requires n <= 0\n{\n    return n - 1\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowIsBroken(report, "before", "n = -9223372036854775808");
    }

    [Test]
    private static async Task Negation_overflow_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync("fn flip(n: Int) -> Int {\n    return -n\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowIsBroken(report, "flip", "n = -9223372036854775808");
    }

    [Test]
    private static async Task Division_overflow_is_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn halve(n: Int, d: Int) -> Int\n    requires d == -1\n{\n    return n / d\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowIsBroken(report, "halve", "n = -9223372036854775808, d = -1");
    }

    [Test]
    private static async Task Multiplying_by_a_fixed_number_overflows_at_its_boundary(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "fn cents(euros: Int) -> Int\n    requires euros >= 0\n{\n    return euros * 100\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowIsBroken(report, "cents", "euros = 92233720368547759");
    }
}
