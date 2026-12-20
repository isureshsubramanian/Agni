using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class WrittenListTests
{
    private const string Total = "fn total(prices: List<Int>) -> Int\n    requires forall p in prices: p >= 0 and p <= 100000\n{\n    return prices.length\n}\n\n";

    private const string SomeBig = "fn some_big(xs: List<Int>) -> Int\n    requires exists x in xs: x > 10\n{\n    return xs.length\n}\n\n";

    private const string Forall = "requires forall p in prices: p >= 0 and p <= 100000";

    private const string Nested = "exists a in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: exists b in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: "
        + "exists c in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: exists d in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: "
        + "exists e in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: exists f in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: "
        + "exists g in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: exists h in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: "
        + "exists i in [\"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\", \"x\"]: ";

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
                new("written decimal and text items satisfy the requires",
                    "fn ftotal(xs: List<Float>) -> Int\n    requires forall x in xs: x >= 0.0 and x <= 1000.0\n{\n    return xs.length\n}\n\n"
                    + "fn named(xs: List<Text>) -> Int\n    requires forall t in xs: t.length >= 1\n{\n    return xs.length\n}\n\n"
                    + MainOf("    let names = [\"a\", \"bc\"]\n    print(\"{ftotal([1.5, 2.5])} {named(names)}\")\n"),
                    [
                        new("ftotal", "requires forall x in xs: x >= 0.0 and x <= 1000.0"),
                        new("named", "requires forall t in xs: t.length >= 1")
                    ], Replay: true),
                new("one written item satisfies bounds",
                    SomeBig + MainOf("    print(\"{some_big([1, 20, 3])}\")\n"),
                    [
                        new("some_big", "requires exists x in xs: x > 10")
                    ], Replay: true),
                new("a decisive first witness stops nested expansion",
                    "fn nested() -> Int\n    ensures " + Nested + "true\n{\n    return 0\n}\n",
                    [new("nested", "ensures " + Nested + "true")], Replay: true),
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
                    new("a later Text witness cannot hide an earlier failed lookup",
                        "fn check(xs: List<Int>) -> Int\n    ensures exists t in [\"\", \"ok\"]: t == \"ok\" or xs[0] == 7\n{\n    return 0\n}\n"
                        + MainOf("    print(\"{check([])}\")\n"),
                        [new("check", "ensures exists t in [\"\", \"ok\"]: t == \"ok\" or xs[0] == 7", "at the return on line")]),
                    new("a negated Float universal cannot turn a failed lookup into false",
                        "fn check(xs: List<Int>) -> Int\n    ensures not (forall t in [0.0, 1.0]: t == 0.0 and xs[0] == 7)\n{\n    return 0\n}\n",
                        [new("check", "ensures not (forall t in [0.0, 1.0]: t == 0.0 and xs[0] == 7)", "at the return on line")]),
                    new("nested written items share the walk budget",
                        "fn nested(flag: Bool) -> Int\n    ensures " + Nested + "flag\n{\n    return 0\n}\n",
                        [new("nested", "ensures " + Nested + "flag", Limits.TooManyPaths)]),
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
