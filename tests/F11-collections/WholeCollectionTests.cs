using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class WholeCollectionTests
{
    private const string Point = "record Point {\n    x: Int\n    y: Int\n}\n\n";

    [Test(Smoke = true)]
    private static Task Collection_loops_preserve_order_and_snapshots(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("forlist",
                WithMain("    let names = [\"tea\", \"jam\", \"bun\"]\n    var all = \"\"\n    for name in names {\n        all = \"{all}{name};\"\n    }\n    print(all)\n    for _ in [1, 2] {\n        print(\"tick\")\n    }"),
                "tea;jam;bun;\ntick\ntick\n"),
            ("forempty",
                WithMain("    let none: List<Int> = []\n    var count = 0\n    for n in none {\n        count = count + n + 1\n    }\n    print(\"{count}\")"),
                "0\n"),
            ("forbreak",
                WithMain("    var total = 0\n    for n in [1, 2, 3, 4, 5, 6] {\n        if n == 2 {\n            continue\n        }\n        if n == 5 {\n            break\n        }\n        total = total + n\n    }\n    print(\"{total}\")"),
                "8\n"),
            ("forrecords",
                Point + "record Path {\n    stops: List<Point>\n}\n\n" + WithMain("    let path = Path(stops: [Point(x: 1, y: 2), Point(x: 3, y: 4)])\n    for p in path.stops {\n        print(\"{p.x + p.y}\")\n    }\n    for p in [Point(x: 0, y: 1)] {\n        print(\"{p}\")\n    }"),
                "3\n7\nPoint(x: 0, y: 1)\n"),
            ("forgeneric",
                "fn count_of<T>(xs: List<T>, keep: fn(T) -> Bool) -> Int {\n    var n = 0\n    for x in xs {\n        if keep(x) {\n            n = n + 1\n        }\n    }\n    return n\n}\n\n"
                    + WithMain("    print(\"{count_of([1, 2, 1], fn(x: Int) -> Bool { x == 1 })} {count_of([\"a\", \"b\"], fn(t: Text) -> Bool { t == \"c\" })}\")"),
                "2 0\n"),
            ("setloop",
                WithMain("    for n in Set([3, 1, 3, 2, 1]) {\n        print(\"{n}\")\n    }"),
                "3\n1\n2\n"),
            ("forsnapshot",
                WithMain("    var xs = [1, 2, 3]\n    for x in xs {\n        mut xs.push(x * 10)\n        mut xs.set(0, 99)\n        print(\"{x}\")\n    }\n    print(\"{xs}\")"),
                "1\n2\n3\n[99, 2, 3, 10, 20, 30]\n"),
            ("forsnapcall",
                "fn grow(mut xs: List<Int>) {\n    mut xs.push(0)\n}\n\n" + WithMain("    var xs = [5, 6]\n    var seen = 0\n    for x in xs {\n        grow(mut xs)\n        seen = seen + 1\n    }\n    print(\"{seen} {xs.length}\")"),
                "2 4\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test(Smoke = true)]
    private static async Task Collection_loops_require_a_supported_input_and_binding(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Body, DiagnosticCodeInfo Code, string? Underline, string? Message)[] rows =
        [
            ("frozen loop variable", "    for x in [1, 2] {\n        x = 3\n    }", DiagnosticCodes.CannotChange, null, null),
            ("duplicate loop variable", "    let x = 1\n    for x in [1, 2] {\n        print(\"{x}\")\n    }", DiagnosticCodes.NameAlreadyUsed, null, null),
            ("single map binding with a block", "    let m = [\"a\": 1]\n    for k in m {\n        print(\"{k}\")\n    }", DiagnosticCodes.NotYetSupported, "m", "over a map"),
            ("loop over an integer", "    for c in 5 {\n        print(\"{c}\")\n    }", DiagnosticCodes.CannotLoopOver, null, "a range 'a..b', a list, a set or a sequence; this is an Int"),
            ("loop over text", "    for c in \"tea\" {\n        print(c)\n    }", DiagnosticCodes.CannotLoopOver, "\"tea\"", null),
            ("pair binding over a list", "for (k, v) in [1] { print(\"{k} {v}\") }", DiagnosticCodes.CannotLoopOver, null, null),
            ("single map binding on one line", "for k in [1: 2] { print(\"{k}\") }", DiagnosticCodes.NotYetSupported, null, null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic diagnostic = BodyRejectedWith(row.Body, row.Code);
                if (row.Message is string message)
                {
                    Check.Contains(message, diagnostic.Message);
                }

                if (row.Underline is string underline)
                {
                    Check.Equal(underline, Underlined(diagnostic), row.Label);
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Collections_and_records_compare_and_print_their_contents(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("equality",
                WithMain("    let a = [1, 2, 3]\n    print(\"{a == [1, 2, 3]} {a == [1, 2]} {a != [3, 2, 1]}\")\n    let m = [\"tea\": 4, \"jam\": 2]\n    print(\"{m == [\"jam\": 2, \"tea\": 4]} {m == [\"tea\": 4]} {m != [\"tea\": 4, \"jam\": 3]}\")\n"
                    + "    print(\"{Set([1, 2, 2]) == Set([2, 1])} {Set([1]) == Set([1, 3])}\")\n    let none: List<Int> = []\n    print(\"{none == []}\")"),
                "true false true\ntrue false true\ntrue false\ntrue\n"),
            ("deepequality",
                Point + "record Bag {\n    items: List<Text>\n}\n\n" + WithMain("    let grid = [[1, 2], [3]]\n    print(\"{grid == [[1, 2], [3]]} {grid == [[1, 2], [4]]}\")\n    let points = [Point(x: 1, y: 2)]\n    print(\"{points == [Point(x: 1, y: 2)]}\")\n"
                    + "    print(\"{Bag(items: [\"a\"]) == Bag(items: [\"a\"])} {Bag(items: [\"a\"]) == Bag(items: [])}\")\n    let shelves = [\"top\": [1], \"low\": [2, 3]]\n    print(\"{shelves == [\"low\": [2, 3], \"top\": [1]]} {grid.contains([3])}\")"),
                "true false\ntrue\ntrue false\ntrue true\n"),
            ("printing",
                Point + WithMain("    print(\"{[1, 2, 3]}\")\n    let quoted = [\"tea\", \"say \\\"hi\\\"\"]\n    print(\"{quoted}\")\n    print(\"{[\"tea\": 4, \"jam\": 2]}\")\n    let none: List<Int> = []\n    let empty: Map<Text, Int> = [:]\n    print(\"{none} {empty}\")\n"
                    + "    print(\"{[[1], [2, 3]]} {[Point(x: 1, y: 2)]} {[1: [\"x\"]]}\")\n    print(\"{[1.5, 2.0]} {[true, false]}\")"),
                "[1, 2, 3]\n[\"tea\", \"say \\\"hi\\\"\"]\n[\"tea\": 4, \"jam\": 2]\n[] [:]\n[[1], [2, 3]] [Point(x: 1, y: 2)] [1: [\"x\"]]\n[1.5, 2.0] [true, false]\n"),
            ("recordprint",
                "record Order {\n    items: List<Text>\n    counts: Map<Text, Int>\n}\n\n" + WithMain("    let o = Order(items: [\"tea\"], counts: [\"tea\": 2])\n    print(\"{o}\")\n    let maybe: List<Int>? = Some([1])\n    print(\"{maybe}\")"),
                "Order(items: [\"tea\"], counts: [\"tea\": 2])\nSome([1])\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }
}
