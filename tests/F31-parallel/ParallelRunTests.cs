using Agni.Core;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Parallel;

internal static class ParallelRunTests
{
    private const string Sums =
        "fn total(xs: List<Int>) -> Int {\n    var sum = 0\n    for x in xs {\n        sum += x\n    }\n\n    return sum\n}\n\n"
        + "fn count(xs: List<Int>) -> Int {\n    return xs.length\n}\n\n";

    private const string Notes =
        "fn note(n: Int) {\n    print(\"note {n}\")\n}\n\n"
        + "fn noted(n: Int) -> Int {\n    print(\"noted {n}\")\n    return n * 10\n}\n\n"
        + "async fn load(n: Int) -> Int {\n    print(\"load {n}\")\n    return n + 100\n}\n\n"
        + "async fn save(n: Int) {\n    print(\"save {n}\")\n}\n\n";

    [Test]
    private static async Task Lowering_prints(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Function, string[] Parts)[] rows =
        [
            ("block",
                Sums + "async fn both(xs: List<Int>) -> Int {\n    let (a, b) = await parallel { total(xs), count(xs) }\n    return a + b\n}\n\nfn main() {\n}\n",
                "both",
                [
                    "async fn both(xs: List<Int>) -> Int\n",
                    "  local temporary $h1: Started<Int>\n",
                    "  set $h1 = (TaskStart (fn $fn$both$1 (CaptureMake (DeepShare xs))))\n",
                    "  set $h2 = (TaskStart (fn $fn$both$2 (CaptureMake (DeepShare xs))))\n",
                    "  set a = (await $h1)\n  set b = (await $h2)\n",
                    "fn $fn$both$1($captures: $captures) -> Int\n",
                    "  set xs = (CaptureGet $captures 0)\n  return (call total xs)\n",
                ]),
            ("nothing and async items",
                Notes + "async fn main() {\n    let n = 3\n    let (_, c, _) = await parallel { note(n), load(n), save(2) }\n    await parallel { note(1), save(n) }\n    print(\"{c}\")\n}\n",
                "main",
                [
                    "  set $h1 = (TaskStart (fn $fn$main$1 (CaptureMake n)))\n",
                    "  set $h3 = (TaskStart (fn $fn$main$3))\n",
                    "  do (await $h1)\n  set c = (await $h2)\n  do (await $h3)\n",
                    "  do (await $h4)\n  do (await $h5)\n",
                    "async fn $fn$main$2($captures: $captures) -> Int\n",
                    "  set $t1 = (await (call load n))\n  return $t1\n",
                    "async fn $fn$main$3() -> Nothing\n  do (await (call save 2))\n  return\n",
                    "fn $fn$main$1($captures: $captures) -> Nothing\n",
                ]),
            ("parallel for",
                Notes + "async fn main() {\n    let xs = [1, 2]\n    let all = await parallel for x in xs { load(x) }\n    await parallel for x in xs { note(x) }\n    print(\"{all}\")\n}\n",
                "main",
                [
                    "  local temporary $t2: List<Started<Int>>\n",
                    "    set x = (ListGet $t1 $t3)\n",
                    "    set $h1 = (TaskStart (fn $fn$main$1 (CaptureMake x)))\n",
                    "    set $t2 = (ListPush $t2 $h1)\n",
                    "    set $t8 = (await (ListGet $t2 $t5))\n    set $t7 = (ListPush $t7 $t8)\n",
                    "  set all = $t7\n",
                    "    do (await (ListGet $t10 $t13))\n",
                ]),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                string printed = CorePrinter.Print(CoreKit.Lower(row.Source));
                foreach (string part in row.Parts)
                {
                    Check.Contains(part, printed);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Interpreter_runs_items_in_order(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string? Stop)[] rows =
        [
            ("results in written order",
                Sums + Notes + "async fn main() {\n    let xs = [4, 5, 6]\n    let (a, b, _) = await parallel { total(xs), count(xs), note(7) }\n"
                + "    let (c, d) = await parallel { noted(2), load(3) }\n    await parallel { note(8), save(9) }\n    print(\"{a} {b} {c} {d}\")\n}\n",
                "note 7\nnoted 2\nload 3\nnote 8\nsave 9\n15 3 20 103\n",
                null),
            ("parallel for keeps the order of the list",
                Notes + "async fn main() {\n    let xs = [3, 1, 2]\n    let loaded = await parallel for x in xs { load(x) }\n"
                + "    let scaled = await parallel for x in xs {\n        let y = x * 2\n        y + loaded.length\n    }\n"
                + "    await parallel for x in [7, 8] { note(x) }\n    let none: List<Int> = []\n    let empty = await parallel for x in none { noted(x) }\n"
                + "    print(\"{loaded} {scaled} {empty}\")\n}\n",
                "load 3\nload 1\nload 2\nnote 7\nnote 8\n[103, 101, 102] [9, 5, 7] []\n",
                null),
            ("a record's own functions by their bare names",
                "record W {\n    id: Int\n\n    fn tax(n: Int) -> Int {\n        return n + id\n    }\n\n    async fn all() -> Text {\n        let (a, b) = await parallel { tax(1), tax(tax(2)) }\n"
                + "        let more = await parallel for x in [3, 4] { tax(x) }\n        return \"{a} {b} {more}\"\n    }\n}\n\nasync fn main() {\n    print(\"{await W(id: 7).all()}\")\n}\n",
                "8 16 [10, 11]\n",
                null),
            ("a stop in an item stops the program",
                "fn half(n: Int) -> Int {\n    return 100 / n\n}\n\nfn note(n: Int) {\n    print(\"note {n}\")\n}\n\n"
                + "async fn main() {\n    let zero = 0\n    let (a, _) = await parallel { half(zero), note(1) }\n    print(\"never {a}\")\n}\n",
                "",
                "Agni stopped the program: division by zero in 100 / 0 at core.agni:2:16"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                CoreKit.Run run = await CoreKit.RunAsync(row.Source, token).ConfigureAwait(false);
                if (row.Stop is null)
                {
                    CoreKit.Finished(run);
                }
                else
                {
                    CoreKit.StoppedWith(run, row.Stop);
                }

                Check.Equal(row.Output, run.Output, "output");
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Captured_collections_are_shared_before_start(CancellationToken cancellationToken)
    {
        const string Shapes =
            "record Box {\n    items: List<Int>\n    label: Text\n}\n\n"
            + "fn size(b: Box) -> Int {\n    return b.items.length\n}\n\n"
            + "fn keys(m: Map<Text, List<Int>>) -> Int {\n    return m.length\n}\n\n"
            + "fn width(rows: List<List<Int>>, extra: Int, name: Text) -> Int {\n    return rows.length + extra + name.length\n}\n\n";
        (string Name, string Source, string[] Shared, string[] Plain, string Output)[] rows =
        [
            ("lists, maps and records are deep-shared; plain values are not",
                Shapes + "async fn main() {\n    let box = Box(items: [1, 2], label: \"b\")\n    let m = [\"a\": [1]]\n    let rows = [[1], [2, 3]]\n    let extra = 4\n    let name = \"nm\"\n"
                + "    let (a, b, c) = await parallel { size(box), keys(m), width(rows, extra, name) }\n    print(\"{a} {b} {c}\")\n}\n",
                ["(DeepShare box)", "(DeepShare m)", "(DeepShare rows)"],
                ["(DeepShare extra)", "(DeepShare name)"],
                "2 1 8\n"),
            ("a var handed over with owned is deep-shared at the start",
                Shapes + "fn take(owned xs: List<Int>) -> Int {\n    var ys = xs\n    mut ys.push(9)\n    return ys.length\n}\n\n"
                + "async fn main() {\n    var spare = [1, 2]\n    mut spare.push(3)\n    let (a, b) = await parallel { take(owned spare), width([[1]], 0, \"\") }\n    print(\"{a} {b}\")\n}\n",
                ["(CaptureMake (DeepShare spare))"],
                [],
                "4 1\n"),
            ("the original stays unchanged after items change their copies",
                "fn grown(xs: List<Int>) -> Int {\n    var ys = xs\n    mut ys.push(1)\n    return ys.length\n}\n\n"
                + "async fn main() {\n    let xs = [5]\n    let (a, b) = await parallel { grown(xs), grown(xs) }\n    print(\"{a} {b} {xs}\")\n}\n",
                ["(DeepShare xs)"],
                [],
                "2 2 [5]\n"),
            ("a record function's own fields are captured through its receiver",
                "record Basket {\n    items: List<Int>\n    name: Text\n\n    async fn sizes(factor: Int) -> Int {\n"
                + "        let (a, b) = await parallel { items.length * factor, name.length }\n        return a + b\n    }\n}\n\n"
                + "async fn main() {\n    let basket = Basket(items: [1, 2], name: \"fruit\")\n    print(\"{await basket.sizes(3)}\")\n}\n",
                ["(CaptureMake (DeepShare $self))"],
                ["(DeepShare factor)"],
                "11\n"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                string printed = CorePrinter.Print(CoreKit.Lower(row.Source));
                foreach (string part in row.Shared)
                {
                    Check.Contains(part, printed);
                }

                foreach (string part in row.Plain)
                {
                    Check.DoesNotContain(part, printed);
                }

                CoreKit.Run run = await CoreKit.RunAsync(row.Source, token).ConfigureAwait(false);
                CoreKit.Finished(run);
                Check.Equal(row.Output, run.Output, "output");
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
