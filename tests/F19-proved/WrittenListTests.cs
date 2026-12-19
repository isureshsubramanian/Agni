using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class WrittenListTests
{
    private const string Total = "fn total(prices: List<Int>) -> Int\n    requires forall p in prices: p >= 0 and p <= 100000\n{\n    return prices.length\n}\n\n";

    private const string SomeBig = "fn some_big(xs: List<Int>) -> Int\n    requires exists x in xs: x > 10\n{\n    return xs.length\n}\n\n";

    private const string Forall = "requires forall p in prices: p >= 0 and p <= 100000";

    private static string MainOf(string body) => "fn main() {\n" + body + "}\n";

    private static string Items(int count) => string.Join(", ", Enumerable.Range(1, count));

    [Test]
    private static async Task A_forall_is_proved_item_by_item_for_a_written_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Total + MainOf("    print(\"{total([120, 250, 75])}\")\n    print(\"{total([])}\")\n    let xs = [0, 100000]\n    print(\"{total(xs)}\")\n"), cancellationToken);
        IsProved(report, "total", Forall);
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task An_exists_is_proved_when_one_written_item_meets_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(SomeBig + MainOf("    print(\"{some_big([1, 20, 3])}\")\n"), cancellationToken);
        IsProved(report, "some_big", "requires exists x in xs: x > 10");
        EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task A_written_item_that_breaks_the_forall_is_never_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NotSure(Verify(Total + MainOf("    print(\"{total([120, -5, 75])}\")\n"), cancellationToken), "total", Forall, "the call on line 8");
        NotSure(Verify(Total + MainOf("    print(\"{total([100001])}\")\n"), cancellationToken), "total", Forall, "the call on line 8");
        NotSure(Verify(SomeBig + MainOf("    print(\"{some_big([1, 2, 10])}\")\n"), cancellationToken), "some_big", "requires exists x in xs: x > 10", "the call on line 8");
        NotSure(Verify(SomeBig + MainOf("    print(\"{some_big([])}\")\n"), cancellationToken), "some_big", "requires exists x in xs: x > 10", "the call on line 8");
    }

    [Test]
    private static async Task A_written_list_changed_after_it_was_written_is_not_followed_by_its_old_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NotSure(Verify(Total + MainOf("    var xs = [1, 2]\n    mut xs.push(-3)\n    print(\"{total(xs)}\")\n"), cancellationToken), "total", Forall, "the call on line 10");
        NotSure(Verify(Total + MainOf("    let xs = [1, -2, 3]\n    print(\"{total(xs[1..3])}\")\n"), cancellationToken), "total", Forall, "the call on line 9");
        IsProved(Verify(Total + MainOf("    let xs = [1, -2, 3]\n    print(\"{total(xs[2..3])}\")\n"), cancellationToken), "total", Forall);
    }

    [Test]
    private static async Task A_written_item_the_prover_does_not_know_stays_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Total + "fn f(a: Int) -> Int {\n    return total([1, a])\n}\n\n" + MainOf("    print(\"{f(2)}\")\n"), cancellationToken);
        NotSure(report, "total", Forall, "the call on line 8, column 12 in f");
        IsProved(
            Verify(Total + "fn g(a: Int) -> Int\n    requires a >= 1 and a <= 9\n{\n    return total([1, a])\n}\n\n" + MainOf("    print(\"{g(2)}\")\n"), cancellationToken),
            "total",
            Forall);
    }

    [Test]
    private static async Task Items_are_followed_up_to_the_limit_of_written_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(32, WrittenLists.MostItems, "the most written items followed one by one");
        IsProved(Verify(Total + MainOf("    print(\"{total([" + Items(32) + "])}\")\n"), cancellationToken), "total", Forall);
        NotSure(Verify(Total + MainOf("    print(\"{total([" + Items(33) + "])}\")\n"), cancellationToken), "total", Forall, "the prover found a case it could not rule out");
    }
}
