using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;

namespace Agni.Tests.Parallel;

internal static class ParallelEmitTests
{
    private const string Sums =
        "fn total(xs: List<Int>) -> Int {\n    var sum = 0\n    for x in xs {\n        sum += x\n    }\n\n    return sum\n}\n\n"
        + "fn count(xs: List<Int>) -> Int {\n    return xs.length\n}\n\n";

    private const string Notes =
        "fn note(n: Int) {\n    print(\"note {n}\")\n}\n\n"
        + "async fn load(n: Int) -> Int {\n    return n + 100\n}\n\n"
        + "async fn save(n: Int) {\n    print(\"save {n}\")\n}\n\n";

    private const string Parse =
        "fn parse(n: Int) -> Result<Int, Text> {\n    if n < 0 {\n        return Err(\"negative {n}\")\n    }\n\n    return Ok(n * 2)\n}\n\n";

    private const string Half = "fn half(n: Int) -> Int {\n    return 100 / n\n}\n\n";

    [Test]
    private static async Task Compiled_results_of_sync_and_async_items(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, bool Sorted, string[] Starts)[] rows =
        [
            ("sync items give their results",
                Sums + "async fn main() {\n    let xs = [4, 5, 6]\n    let (a, b) = await parallel { total(xs), count(xs) }\n    print(\"{a} {b}\")\n}\n",
                "15 3\n", false, ["Start"]),
            ("async items give their results",
                Notes + "async fn main() {\n    let n = 3\n    let (a, b) = await parallel { load(n), load(1) }\n    print(\"{a} {b}\")\n}\n",
                "103 101\n", false, ["StartAsync"]),
            ("a generic record's tasks, inline functions and loop promises",
                "record Box<T> {\n    item: T\n\n    fn count(n: Int) -> Int\n        requires n >= 0 and n < 100\n    {\n        let keep = item\n        let same = fn() -> T { keep }\n        let _ = same()\n        var i = 0\n"
                + "        while i < n\n            invariant i >= 0 and i <= n\n            decreases n - i\n        {\n            i += 1\n        }\n        return i\n    }\n\n"
                + "    async fn go() -> Text {\n        let (a, b) = await parallel { count(3), item }\n        return \"{a} {b}\"\n    }\n}\n\nasync fn main() {\n    let box = Box(item: \"hi\")\n    print(\"{await box.go()}\")\n}\n",
                "3 hi\n", false, ["Start"]),
            ("nothing-giving sync and async items all run",
                Notes + "async fn main() {\n    await parallel { note(1), save(2), note(3) }\n    let (_, c) = await parallel { save(4), load(5) }\n    print(\"done {c}\")\n}\n",
                "done 105\nnote 1\nnote 3\nsave 2\nsave 4\n", true, ["Start", "StartAsync"]),
            ("parallel for keeps the order of the list",
                Notes + "async fn main() {\n    let xs = [3, 1, 2]\n    let loaded = await parallel for x in xs { load(x) }\n"
                + "    let scaled = await parallel for x in xs {\n        let y = x * 2\n        y + loaded.length\n    }\n"
                + "    await parallel for x in [7, 8] { note(x) }\n    print(\"{loaded} {scaled}\")\n}\n",
                "[103, 101, 102] [9, 5, 7]\nnote 7\nnote 8\n", true, ["Start", "StartAsync"]),
            ("generic functions and record functions as items",
                "record Cart {\n    items: List<Int>\n    factor: Int\n\n    fn sizes() -> Int {\n        return items.length * factor\n    }\n}\n\n"
                + "fn first<T>(xs: List<T>) -> Int {\n    return xs.length\n}\n\n"
                + "async fn both<T>(xs: List<T>, ys: List<T>) -> Int {\n    let (a, b) = await parallel { first(xs), first(ys) }\n    return a + b\n}\n\n"
                + "async fn main() {\n    let cart = Cart(items: [1, 2, 3], factor: 2)\n    let (s, n) = await parallel { cart.sizes(), both([\"a\"], [\"b\", \"c\"]) }\n    print(\"{s} {n}\")\n}\n",
                "6 3\n", false, ["Start", "StartAsync"]),
            ("a task's copy never changes the original",
                "fn grow(xs: List<Int>) -> List<Int> {\n    var copy = xs\n    mut copy.push(99)\n    return copy\n}\n\n"
                + "async fn main() {\n    let xs = [1, 2]\n    let m = [\"a\": [1]]\n    let (g, h) = await parallel { grow(xs), grow(xs) }\n"
                + "    let (k, _) = await parallel { m.length, grow(xs) }\n    print(\"{g} {h} {xs} {k}\")\n}\n",
                "[1, 2, 99] [1, 2, 99] [1, 2] 1\n", false, ["Start"]),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                CoreKit.Run interpreted = await CoreKit.RunAsync(row.Source, token).ConfigureAwait(false);
                CoreKit.Finished(interpreted);
                Check.Equal(row.Output, Lines(interpreted.Output, row.Sorted), "what the interpreter printed");

                using CodeGenKit kit = CodeGenKit.Open("f31emit");
                ProgramFiles files = await kit.CompileOrFailAsync(row.Source, "f31emit.agni", token).ConfigureAwait(false);
                Check.SameItems(row.Starts, StartCalls(files), "the AgniParallel calls in the compiled program");
                ProcessResult run = await kit.RunAsync(files, token).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
                Check.Equal(row.Output, Lines(run.Output, row.Sorted), "what the compiled program printed");
                Check.Equal(string.Empty, run.Error, "standard error");
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Failures_stay_in_their_slot(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] rows =
        [
            ("a failed result stays in its own slot",
                Parse + "async fn main() {\n    let (a, b, c) = await parallel { parse(-1), parse(4), parse(0) }\n    print(\"{a} {b} {c}\")\n}\n",
                "Err(\"negative -1\") Ok(8) Ok(0)\n"),
            ("every item is waited for after a failure",
                Parse + "fn noted(n: Int) -> Int {\n    print(\"noted {n}\")\n    return n\n}\n\n"
                + "async fn main() {\n    let (a, b) = await parallel { parse(-3), noted(7) }\n    print(\"{a} {b}\")\n}\n",
                "noted 7\nErr(\"negative -3\") 7\n"),
            ("parallel for keeps each failure at its index",
                Parse + "fn find(n: Int) -> Int? {\n    if n == 0 {\n        return None\n    }\n\n    return Some(n)\n}\n\n"
                + "async fn main() {\n    let all = await parallel for x in [1, -2, 3] { parse(x) }\n    let found = await parallel for x in [0, 5] { find(x) }\n    print(\"{all} {found}\")\n}\n",
                "[Ok(2), Err(\"negative -2\"), Ok(6)] [None, Some(5)]\n"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, token =>
                BindingKit.SameEverywhereAsync("f31slot", row.Source, row.Output, 0, null, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task A_stop_in_a_task_stops_once(CancellationToken cancellationToken)
    {
        (string Name, string Source)[] rows =
        [
            ("two items stop at once",
                Half + "fn twice(n: Int) -> Int {\n    return half(n)\n}\n\n"
                + "async fn main() {\n    let zero = 0\n    let (a, b) = await parallel { half(zero), twice(zero) }\n    print(\"never {a} {b}\")\n}\n"),
            ("every item of a parallel for stops",
                Half + "async fn main() {\n    let all = await parallel for x in [0, 0, 0, 0, 0, 0, 0, 0] { half(x) }\n    print(\"never {all}\")\n}\n"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, token =>
                BindingKit.SameEverywhereAsync("f31stop", row.Source, string.Empty, 70, "Agni stopped the program: division by zero in 100 / 0 at f31stop.agni:2:16", token),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Lines(string output, bool sorted)
    {
        string text = output.ReplaceLineEndings("\n");
        if (!sorted)
        {
            return text;
        }

        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Array.Sort(lines, StringComparer.Ordinal);
        return string.Concat(lines.Select(static line => line + "\n"));
    }

    private static string[] StartCalls(ProgramFiles files)
    {
        using var pe = new PEReader(File.OpenRead(files.ProgramPath));
        MetadataReader reader = pe.GetMetadataReader();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (MemberReferenceHandle handle in reader.MemberReferences)
        {
            MemberReference member = reader.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference
                && reader.GetString(reader.GetTypeReference((TypeReferenceHandle)member.Parent).Name) == "AgniParallel")
            {
                names.Add(reader.GetString(member.Name));
            }
        }

        return [.. names];
    }
}
