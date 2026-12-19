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
    private static Task Written_list_requires_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proved quantified requires", Written_items_can_prove_quantified_requires),
                ("unknown item facts", Written_list_requires_depend_on_the_items_the_prover_can_follow),
            ],
            cancellationToken);

    private static async Task Written_items_can_prove_quantified_requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("all written items satisfy bounds",
                    Total + MainOf("    print(\"{total([120, 250, 75])}\")\n    print(\"{total([])}\")\n    let xs = [0, 100000]\n    print(\"{total(xs)}\")\n"),
                    [
                        new("total", Forall)
                    ], Replay: true),
                new("one written item satisfies bounds",
                    SomeBig + MainOf("    print(\"{some_big([1, 20, 3])}\")\n"),
                    [
                        new("some_big", "requires exists x in xs: x > 10")
                    ], Replay: true),
            ],
            cancellationToken);
    }

    private static async Task Written_list_requires_depend_on_the_items_the_prover_can_follow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, int? MostItems, ProofCase[] Cases)[] cases =
        [
            ("quantifier has no proof", null,
                [
                    new("negative item", Total + MainOf("    print(\"{total([120, -5, 75])}\")\n"),
                        [new("total", Forall, "the call on line 8")]),
                    new("item above upper limit", Total + MainOf("    print(\"{total([100001])}\")\n"),
                        [new("total", Forall, "the call on line 8")]),
                    new("no witness", SomeBig + MainOf("    print(\"{some_big([1, 2, 10])}\")\n"),
                        [new("some_big", "requires exists x in xs: x > 10", "the call on line 8")]),
                    new("empty list has no witness", SomeBig + MainOf("    print(\"{some_big([])}\")\n"),
                        [new("some_big", "requires exists x in xs: x > 10", "the call on line 8")]),
                ]),
            ("mutation and slicing", null,
                [
                    new("negative item pushed", Total + MainOf("    var xs = [1, 2]\n    mut xs.push(-3)\n    print(\"{total(xs)}\")\n"),
                        [new("total", Forall, "the call on line 10")]),
                    new("slice includes negative item", Total + MainOf("    let xs = [1, -2, 3]\n    print(\"{total(xs[1..3])}\")\n"),
                        [new("total", Forall, "the call on line 9")]),
                    new("slice excludes negative item", Total + MainOf("    let xs = [1, -2, 3]\n    print(\"{total(xs[2..3])}\")\n"),
                        [new("total", Forall)]),
                ]),
            ("item from a parameter", null,
                [
                    new("unbounded parameter", Total + "fn f(a: Int) -> Int {\n    return total([1, a])\n}\n\n" + MainOf("    print(\"{f(2)}\")\n"),
                        [new("total", Forall, "the call on line 8, column 12 in f")]),
                    new("bounded parameter", Total + "fn g(a: Int) -> Int\n    requires a >= 1 and a <= 9\n{\n    return total([1, a])\n}\n\n" + MainOf("    print(\"{g(2)}\")\n"),
                        [new("total", Forall)]),
                ]),
            ("item count limit", 32,
                [
                    new("at limit", Total + MainOf("    print(\"{total([" + Items(32) + "])}\")\n"),
                        [new("total", Forall)]),
                    new("above limit", Total + MainOf("    print(\"{total([" + Items(33) + "])}\")\n"),
                        [new("total", Forall, "the prover found a case it could not rule out")]),
                ]),
        ];
        foreach (var row in cases)
        {
            try
            {
                if (row.MostItems is int mostItems)
                {
                    Check.Equal(mostItems, WrittenLists.MostItems, "the most written items followed one by one");
                }

                CheckProofCases(row.Cases, cancellationToken);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }
}
