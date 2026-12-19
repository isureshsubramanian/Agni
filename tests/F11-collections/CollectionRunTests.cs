using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;

namespace Agni.Tests.Collections;

internal static class CollectionRunTests
{
    [Test(Smoke = true)]
    private static async Task The_orders_sample_runs_the_same_in_the_interpreter_and_the_compiled_program(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("orders", cancellationToken).ConfigureAwait(false);
        await RunsAsync("orders", source, "2 3 12\ntea\ncake costs 5\ntrue\n", cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static Task List_operations_work_for_different_item_types(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("intlist",
                WithMain("    var xs = [10, 20, 30]\n    mut xs.push(40)\n    let part = xs[1..3]\n    print(\"{xs.length} {xs[0]} {xs[3]} {part.length} {part[0]} {part[1]}\")\n"
                    + "    print(\"{xs.contains(30)} {xs.contains(31)} {xs[0..0].length} {xs[4..4].length}\")"),
                "4 10 40 2 20 30\ntrue false 0 0\n"),
            ("bytelist",
                WithMain("    var bs: List<Byte> = [0, 7, 255]\n    mut bs.push(128)\n    let b: Byte = 7\n    print(\"{bs.length} {bs[2]} {bs[3]} {bs.contains(b)} {bs.contains(9)}\")\n    let tail = bs[2..4]\n    print(\"{tail[0]} {tail[1]}\")"),
                "4 255 128 true false\n255 128\n"),
            ("floatlist",
                WithMain("    var xs = [0.5, 1.25]\n    mut xs.push(0.1 + 0.2)\n    let zero = 0.0\n    mut xs.push(zero / zero)\n    print(\"{xs.length} {xs[1]} {xs.contains(0.5)} {xs.contains(0.3)} {xs.contains(zero / zero)} {xs.contains(-0.0)}\")"),
                "4 1.25 true false false false\n"),
            ("textlist",
                "record Point {\n    x: Int\n    y: Int\n}\n\n" + WithMain("    let words = [\"tea\", \"cake\"]\n    let points = [Point(x: 1, y: 2), Point(x: 3, y: 4)]\n    print(\"{words.contains(\"cake\")} {words.contains(\"Cake\")} {points.contains(Point(x: 3, y: 4))} {points.contains(Point(x: 4, y: 3))}\")\n    print(\"{points[1]}\")"),
                "true false true false\nPoint(x: 3, y: 4)\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test(Smoke = true)]
    private static Task Map_operations_work_for_different_key_and_value_types(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("textmap",
                WithMain("    var prices = [\"tea\": 4, \"cake\": 5]\n    mut prices.set(\"bun\", 3)\n    mut prices.set(\"tea\", 6)\n    print(\"{prices.length} {prices.contains(\"bun\")} {prices.contains(\"pie\")}\")\n"
                    + "    print(\"{prices.get(\"tea\")} {prices.get(\"pie\")}\")\n    var empty: Map<Text, Int> = [:]\n    print(\"{empty.length}\")"),
                "3 true false\nSome(6) None\n0\n"),
            ("bytemap",
                WithMain("    var m: Map<Byte, Float> = [1: 0.5, 200: 2.5]\n    mut m.set(7, 1.5)\n    let k: Byte = 200\n    print(\"{m.length} {m.get(k)} {m.contains(7)} {m.contains(8)}\")"),
                "3 Some(2.5) true false\n"),
            ("intmap",
                WithMain("    var seen: Map<Int, Bool> = [:]\n    for i in 0..4 {\n        mut seen.set(i * i, i % 2 == 0)\n    }\n    let flags = [true: \"yes\", false: \"no\"]\n    print(\"{seen.length} {seen.get(9)} {seen.get(4)} {flags.get(true)}\")"),
                "4 Some(false) Some(true) Some(\"yes\")\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test(Smoke = true)]
    private static Task Collection_copies_keep_their_values_after_mutation(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("copyfirst",
                WithMain("    var xs = [1, 2]\n    let ys = xs\n    mut xs.push(3)\n    var zs = xs\n    mut zs.push(4)\n    mut xs.push(5)\n    print(\"{ys.length} {xs.length} {zs.length} {xs[3]} {zs[3]}\")"),
                "2 4 4 5 4\n"),
            ("frozenarg",
                "fn grown(xs: List<Int>) -> List<Int> {\n    var copy = xs\n    mut copy.push(99)\n    return copy\n}\n\n"
                    + WithMain("    var xs = [1]\n    let bigger = grown(xs)\n    mut xs.push(2)\n    print(\"{xs.length} {bigger.length} {xs[1]} {bigger[1]}\")"),
                "2 2 2 99\n"),
            ("recordlist",
                "record Basket {\n    items: List<Text>\n}\n\n"
                    + WithMain("    var basket = Basket(items: [\"tea\"])\n    let saved = basket\n    mut basket.items.push(\"cake\")\n    let items = basket.items\n    mut basket.items.push(\"bun\")\n    print(\"{saved.items.length} {items.length} {basket.items.length} {basket.items[2]}\")"),
                "1 2 3 bun\n"),
            ("nested",
                WithMain("    var grid = [[1, 2], [3]]\n    var row = grid[0]\n    mut row.push(9)\n    mut grid.push(row)\n    mut row.push(10)\n    print(\"{grid[0].length} {row.length} {grid[2].length} {grid.length}\")"),
                "2 4 3 3\n"),
            ("mapcopy",
                WithMain("    var stock = [\"tea\": 1]\n    let saved = stock\n    mut stock.set(\"tea\", 2)\n    mut stock.set(\"cake\", 3)\n    print(\"{saved.get(\"tea\")} {saved.length} {stock.get(\"tea\")} {stock.length}\")"),
                "Some(1) 1 Some(2) 2\n"),
            ("Map_copy", WithMain("var m = [2: 20]\nlet saved = m\nmut m.set(1, 10)\nprint(\"{saved} {m}\")"), "[2: 20] [2: 20, 1: 10]\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task A_mut_parameter_pushes_into_the_callers_list(CancellationToken cancellationToken) =>
        RunsAsync(
            "mutarg",
            "fn add_two(mut xs: List<Int>) {\n    mut xs.push(1)\n    mut xs.push(2)\n}\n\n"
                + WithMain("    var xs: List<Int> = []\n    let before = xs\n    add_two(mut xs)\n    add_two(mut xs)\n    print(\"{before.length} {xs.length}\")"),
            "0 4\n",
            cancellationToken);

    [Test]
    private static Task Pushing_in_a_loop_builds_the_whole_list(CancellationToken cancellationToken) =>
        RunsAsync(
            "loop",
            WithMain("    var squares: List<Int> = []\n    for i in 0..1000 {\n        mut squares.push(i * i)\n    }\n    var sum = 0\n    for i in 0..squares.length {\n        sum += squares[i]\n    }\n    print(\"{squares.length} {squares[999]} {sum}\")"),
            "1000 998001 332833500\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Generic_functions_operate_on_and_return_collections(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("generic",
                "record Point {\n    x: Int\n}\n\nfn first<T>(xs: List<T>) -> T? {\n    if xs.length == 0 {\n        return None\n    }\n    return Some(xs[0])\n}\n\n"
                    + WithMain("    let none: List<Float> = []\n    print(\"{first([3, 4])} {first([\"a\"])} {first(none)}\")\n    let b: List<Byte> = [9]\n    print(\"{first(b)} {first([Point(x: 1)])}\")\n"
                    + "    match first([[5, 6]]) {\n        Some(row) => print(\"{row.length} {row[1]}\")\n        None => print(\"none\")\n    }"),
                "Some(3) Some(\"a\") None\nSome(9) Some(Point(x: 1))\n2 6\n"),
            ("genericmut",
                "fn append<T>(mut xs: List<T>, item: T) {\n    mut xs.push(item)\n}\n\nfn twice<T>(item: T) -> List<T> {\n    var xs: List<T> = []\n    append(mut xs, item)\n    append(mut xs, item)\n    return xs\n}\n\n"
                    + "fn count<A, B>(xs: List<A>, ys: List<B>) -> Int {\n    return xs.length + ys.length\n}\n\n"
                    + WithMain("    let words = twice(\"hi\")\n    var rows = twice([1])\n    var row = rows[0]\n    mut row.push(2)\n    print(\"{words.length} {words[1]} {rows[0].length} {row.length} {count([1.5], words)}\")"),
                "2 hi 1 2 3\n"),
            ("genericresult",
                "fn at<T>(xs: List<T>, i: Int) -> Result<T, Text> {\n    if i < 0 or i >= xs.length {\n        return Err(\"no item {i}\")\n    }\n    return Ok(xs[i])\n}\n\n"
                    + WithMain("    let words = [\"a\"]\n    print(\"{at([1, 2], 1)} {at(words, 3)}\")"),
                "Ok(2) Err(\"no item 3\")\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test(Smoke = true)]
    private static async Task Invalid_list_access_stops_with_its_source_location(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output, string Stop)[] rows =
        [
            ("badindex",
                WithMain("    let xs = [1, 2, 3]\n    print(\"{xs[2]}\")\n    print(\"{xs[10]}\")"),
                "3\n",
                "Agni stopped the program: list index out of range in a list of 3 items with index 10 at f11badindex.agni:4:15"),
            ("negindex",
                WithMain("    let xs: List<Byte> = [1]\n    let i = 0 - 1\n    print(\"{xs[i]}\")"),
                string.Empty,
                "Agni stopped the program: list index out of range in a list of 1 item with index -1 at f11negindex.agni:4:15"),
            ("badslice",
                WithMain("    let xs = [1.5, 2.5]\n    print(\"{xs[1..2].length}\")\n    let part = xs[1..3]"),
                "1\n",
                "Agni stopped the program: list index out of range in a list of 2 items with range 1..3 at f11badslice.agni:4:18"),
            ("genericindex",
                "fn last<T>(xs: List<T>) -> T {\n    return xs[xs.length]\n}\n\n" + WithMain("    print(last([\"a\"]))"),
                string.Empty,
                "Agni stopped the program: list index out of range in a list of 1 item with index 1 at f11genericindex.agni:2:14"),
            ("listsetbad",
                WithMain("    var xs = [1, 2, 3]\n    mut xs.set(0, 5)\n    print(\"{xs}\")\n    mut xs.set(3, 9)"),
                "[5, 2, 3]\n",
                "Agni stopped the program: list index out of range in a list of 3 items with index 3 at f11listsetbad.agni:5:12"),
            ("fnstop",
                WithMain("    let xs = [1]\n    let at = fn(i: Int) -> Int { xs[i] }\n    print(\"{at(0)}\")\n    print(\"{at(4)}\")"),
                "1\n",
                "Agni stopped the program: list index out of range in a list of 1 item with index 4 at f11fnstop.agni:3:36"),
        ];
        foreach (var row in rows)
        {
            try
            {
                await StopsAsync(row.Label, row.Source, row.Output, row.Stop, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"[{row.Label}] {exception.Message}", exception);
            }
        }
    }
}
