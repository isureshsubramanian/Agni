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
    private static Task A_for_loop_goes_through_a_list_in_order(CancellationToken cancellationToken) =>
        RunsAsync(
            "forlist",
            WithMain("    let names = [\"tea\", \"jam\", \"bun\"]\n    var all = \"\"\n    for name in names {\n        all = \"{all}{name};\"\n    }\n    print(all)\n    for _ in [1, 2] {\n        print(\"tick\")\n    }"),
            "tea;jam;bun;\ntick\ntick\n",
            cancellationToken);

    [Test]
    private static Task A_for_loop_over_an_empty_list_runs_no_times(CancellationToken cancellationToken) =>
        RunsAsync(
            "forempty",
            WithMain("    let none: List<Int> = []\n    var count = 0\n    for n in none {\n        count = count + n + 1\n    }\n    print(\"{count}\")"),
            "0\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_loop_sees_the_list_as_it_was_when_the_loop_started(CancellationToken cancellationToken) =>
        RunsAsync(
            "forsnapshot",
            WithMain("    var xs = [1, 2, 3]\n    for x in xs {\n        mut xs.push(x * 10)\n        mut xs.set(0, 99)\n        print(\"{x}\")\n    }\n    print(\"{xs}\")"),
            "1\n2\n3\n[99, 2, 3, 10, 20, 30]\n",
            cancellationToken);

    [Test]
    private static Task A_loop_over_a_list_a_function_changes_keeps_its_snapshot(CancellationToken cancellationToken) =>
        RunsAsync(
            "forsnapcall",
            "fn grow(mut xs: List<Int>) {\n    mut xs.push(0)\n}\n\n" + WithMain("    var xs = [5, 6]\n    var seen = 0\n    for x in xs {\n        grow(mut xs)\n        seen = seen + 1\n    }\n    print(\"{seen} {xs.length}\")"),
            "2 4\n",
            cancellationToken);

    [Test]
    private static Task Breaking_and_continuing_work_inside_a_loop_over_a_list(CancellationToken cancellationToken) =>
        RunsAsync(
            "forbreak",
            WithMain("    var total = 0\n    for n in [1, 2, 3, 4, 5, 6] {\n        if n == 2 {\n            continue\n        }\n        if n == 5 {\n            break\n        }\n        total = total + n\n    }\n    print(\"{total}\")"),
            "8\n",
            cancellationToken);

    [Test]
    private static Task A_loop_goes_through_a_list_of_records_and_a_list_kept_in_a_record(CancellationToken cancellationToken) =>
        RunsAsync(
            "forrecords",
            Point + "record Path {\n    stops: List<Point>\n}\n\n" + WithMain("    let path = Path(stops: [Point(x: 1, y: 2), Point(x: 3, y: 4)])\n    for p in path.stops {\n        print(\"{p.x + p.y}\")\n    }\n    for p in [Point(x: 0, y: 1)] {\n        print(\"{p}\")\n    }"),
            "3\n7\nPoint(x: 0, y: 1)\n",
            cancellationToken);

    [Test]
    private static Task A_generic_function_loops_over_a_list_of_its_type(CancellationToken cancellationToken) =>
        RunsAsync(
            "forgeneric",
            "fn count_of<T>(xs: List<T>, keep: fn(T) -> Bool) -> Int {\n    var n = 0\n    for x in xs {\n        if keep(x) {\n            n = n + 1\n        }\n    }\n    return n\n}\n\n"
                + WithMain("    print(\"{count_of([1, 2, 1], fn(x: Int) -> Bool { x == 1 })} {count_of([\"a\", \"b\"], fn(t: Text) -> Bool { t == \"c\" })}\")"),
            "2 0\n",
            cancellationToken);

    [Test]
    private static async Task The_loop_value_is_frozen_and_named_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    for x in [1, 2] {\n        x = 3\n    }", DiagnosticCodes.CannotChange);
        BodyRejectedWith("    let x = 1\n    for x in [1, 2] {\n        print(\"{x}\")\n    }", DiagnosticCodes.NameAlreadyUsed);
    }

    [Test(Smoke = true)]
    private static async Task A_loop_over_a_map_or_a_plain_value_is_refused_with_a_clear_message(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic map = BodyRejectedWith("    let m = [\"a\": 1]\n    for k in m {\n        print(\"{k}\")\n    }", DiagnosticCodes.NotYetSupported);
        Check.Contains("over a map", map.Message);
        Check.Equal("m", Underlined(map), "the map");
        Diagnostic number = BodyRejectedWith("    for c in 5 {\n        print(\"{c}\")\n    }", DiagnosticCodes.CannotLoopOver);
        Check.Contains("a range 'a..b', a list or a set; this is an Int", number.Message);
        Diagnostic text = BodyRejectedWith("    for c in \"tea\" {\n        print(c)\n    }", DiagnosticCodes.CannotLoopOver);
        Check.Equal("\"tea\"", Underlined(text), "the text");
    }

    [Test(Smoke = true)]
    private static Task Lists_maps_and_sets_compare_item_by_item(CancellationToken cancellationToken) =>
        RunsAsync(
            "equality",
            WithMain("    let a = [1, 2, 3]\n    print(\"{a == [1, 2, 3]} {a == [1, 2]} {a != [3, 2, 1]}\")\n    let m = [\"tea\": 4, \"jam\": 2]\n    print(\"{m == [\"jam\": 2, \"tea\": 4]} {m == [\"tea\": 4]} {m != [\"tea\": 4, \"jam\": 3]}\")\n"
                + "    print(\"{Set([1, 2, 2]) == Set([2, 1])} {Set([1]) == Set([1, 3])}\")\n    let none: List<Int> = []\n    print(\"{none == []}\")"),
            "true false true\ntrue false true\ntrue false\ntrue\n",
            cancellationToken);

    [Test]
    private static Task Nested_collections_and_records_holding_lists_compare_deeply(CancellationToken cancellationToken) =>
        RunsAsync(
            "deepequality",
            Point + "record Bag {\n    items: List<Text>\n}\n\n" + WithMain("    let grid = [[1, 2], [3]]\n    print(\"{grid == [[1, 2], [3]]} {grid == [[1, 2], [4]]}\")\n    let points = [Point(x: 1, y: 2)]\n    print(\"{points == [Point(x: 1, y: 2)]}\")\n"
                + "    print(\"{Bag(items: [\"a\"]) == Bag(items: [\"a\"])} {Bag(items: [\"a\"]) == Bag(items: [])}\")\n    let shelves = [\"top\": [1], \"low\": [2, 3]]\n    print(\"{shelves == [\"low\": [2, 3], \"top\": [1]]} {grid.contains([3])}\")"),
            "true false\ntrue\ntrue false\ntrue true\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Lists_and_maps_print_with_brackets_and_quoted_text(CancellationToken cancellationToken) =>
        RunsAsync(
            "printing",
            Point + WithMain("    print(\"{[1, 2, 3]}\")\n    let quoted = [\"tea\", \"say \\\"hi\\\"\"]\n    print(\"{quoted}\")\n    print(\"{[\"tea\": 4, \"jam\": 2]}\")\n    let none: List<Int> = []\n    let empty: Map<Text, Int> = [:]\n    print(\"{none} {empty}\")\n"
                + "    print(\"{[[1], [2, 3]]} {[Point(x: 1, y: 2)]} {[1: [\"x\"]]}\")\n    print(\"{[1.5, 2.0]} {[true, false]}\")"),
            "[1, 2, 3]\n[\"tea\", \"say \\\"hi\\\"\"]\n[\"tea\": 4, \"jam\": 2]\n[] [:]\n[[1], [2, 3]] [Point(x: 1, y: 2)] [1: [\"x\"]]\n[1.5, 2.0] [true, false]\n",
            cancellationToken);

    [Test]
    private static Task A_map_prints_in_the_order_its_keys_were_first_added(CancellationToken cancellationToken) =>
        RunsAsync(
            "maporder",
            WithMain("    var m = [\"b\": 1]\n    mut m.set(\"a\", 2)\n    mut m.set(\"b\", 3)\n    mut m.set(\"c\", 4)\n    print(\"{m}\")"),
            "[\"b\": 3, \"a\": 2, \"c\": 4]\n",
            cancellationToken);

    [Test]
    private static Task A_record_holding_a_list_or_a_map_prints_it(CancellationToken cancellationToken) =>
        RunsAsync(
            "recordprint",
            "record Order {\n    items: List<Text>\n    counts: Map<Text, Int>\n}\n\n" + WithMain("    let o = Order(items: [\"tea\"], counts: [\"tea\": 2])\n    print(\"{o}\")\n    let maybe: List<Int>? = Some([1])\n    print(\"{maybe}\")"),
            "Order(items: [\"tea\"], counts: [\"tea\": 2])\nSome([1])\n",
            cancellationToken);
}
