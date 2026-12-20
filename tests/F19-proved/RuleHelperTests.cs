using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class RuleHelperTests
{
    private const string Small = "fn small(n: Int) -> Bool {\n    return n >= 0 and n <= 100\n}\n\ntype Pct = Int where small(value)\n\n";

    [Test]
    private static async Task Range_rule_helpers_give_the_facts_they_check(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckProofCases(
            [
                new("checked conversion",
                    Small + "type Plain = Int where value >= 0 and value <= 100\n\n"
                    + "fn through(n: Int) -> Int\n    ensures result <= 100\n{\n    let p: Pct = n\n    return p\n}\n\n"
                    + "fn direct(n: Int) -> Int\n    ensures result >= 0\n{\n    let p: Plain = n\n    return p\n}\n\n"
                    + "fn main() {\n    print(\"{through(5)} {direct(5)}\")\n}\n",
                    [
                        new("through", "ensures result <= 100"),
                        new("direct", "ensures result >= 0")
                    ], Replay: true),
                new("nested helpers",
                    "fn low(n: Int) -> Bool {\n    return n >= 1\n}\n\nfn high(n: Int) -> Bool {\n    return n <= 25\n}\n\n"
                    + "fn within(n: Int) -> Bool {\n    let lower = low(n)\n    return lower and high(n)\n}\n\n"
                    + "type Few = Int where within(value)\n\n"
                    + "fn bump(f: Few) -> Int\n    ensures result >= 2 and result <= 26\n{\n    return f + 1\n}\n",
                    [
                        new("bump", "ensures result >= 2 and result <= 26")
                    ], OverflowFunction: "bump", Replay: true),
                new("insufficient bounds",
                    Small + "fn double(p: Pct) -> Int\n    ensures result <= 150\n{\n    return p + p\n}\n\n"
                    + "fn pick(n: Int) -> Bool {\n    if n > 1000 {\n        return true\n    }\n    return n <= 50\n}\n\n"
                    + "type Odd = Int where pick(value)\n\n"
                    + "fn odd(o: Odd) -> Int\n    ensures result <= 50\n{\n    return o\n}\n",
                    [
                        new("double", "ensures result <= 150", string.Empty),
                        new("odd", "ensures result <= 50", string.Empty)
                    ], Replay: true),
                new("long chain and shorter chain",
                    LongHelperChain(),
                    [
                        new("twice", "ensures result <= 20", string.Empty),
                        new("again", "ensures result <= 20"),
                    ], Replay: true),
            ],
            cancellationToken);
    }

    private static string LongHelperChain()
    {
        var source = new System.Text.StringBuilder();
        const int Links = 20;
        for (int i = 0; i < Links; i++)
        {
            source.Append("fn link").Append(i).Append("(n: Int) -> Bool {\n    return link").Append(i + 1).Append("(n)\n}\n\n");
        }

        source.Append("fn link").Append(Links).Append("(n: Int) -> Bool {\n    return n >= 0 and n <= 10\n}\n\n");
        source.Append("type Deep = Int where link0(value)\n\n");
        source.Append("fn twice(d: Deep) -> Int\n    ensures result <= 20\n{\n    return d + d\n}\n\n");
        source.Append("type Near = Int where link").Append(Links - 3).Append("(value)\n\n");
        source.Append("fn again(d: Near) -> Int\n    ensures result <= 20\n{\n    return d + d\n}\n");
        return source.ToString();
    }
}
