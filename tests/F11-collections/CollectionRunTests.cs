using System.Diagnostics;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Collections;

internal static class CollectionRunTests
{
    [Test(Smoke = true)]
    private static async Task List_map_and_set_operations_work_for_different_types(CancellationToken cancellationToken)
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
            (
                "loop",
                WithMain("    var squares: List<Int> = []\n    for i in 0..1000 {\n        mut squares.push(i * i)\n    }\n    var sum = 0\n    for i in 0..squares.length {\n        sum += squares[i]\n    }\n    print(\"{squares.length} {squares[999]} {sum}\")"),
                "1000 998001 332833500\n"),
            ("listget",
                WithMain("    let xs = [10, 20]\n    print(\"{xs.get(0)} {xs.get(1)} {xs.get(2)} {xs.get(-1)}\")\n    match xs.get(1) {\n        Some(v) => print(\"got {v}\")\n        None => print(\"none\")\n    }\n    let words = [\"a\"]\n    print(\"{words.get(0)}\")"),
                "Some(10) Some(20) None None\ngot 20\nSome(\"a\")\n"),
            ("getcopy",
                WithMain("    let grid = [[1], [2]]\n    var inner = grid.get(0).unwrap()\n    mut inner.push(9)\n    print(\"{inner} {grid}\")"),
                "[1, 9] [[1], [2]]\n"),
            ("add", WithMain("var s = Set([1])\nmut s.add(2)\nprint(\"{s}\")"), "Set([1, 2])\n"),
            ("duplicate", WithMain("var s = Set([1])\nmut s.add(1)\nprint(\"{s}\")"), "Set([1])\n"),
            ("remove", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nprint(\"{s}\")"), "Set([2])\n"),
            ("missing", WithMain("var s = Set([1])\nmut s.remove(2)\nprint(\"{s}\")"), "Set([1])\n"),
            ("readd", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nmut s.add(1)\nprint(\"{s}\")"), "Set([2, 1])\n"),
            (
                "sets",
                WithMain("    let s = Set([3, 1, 3, 2, 1])\n    print(\"{s.length} {s.contains(2)} {s.contains(5)}\")\n    let words: Set<Text> = Set([\"tea\", \"tea\"])\n    print(\"{words.length} {words.contains(\"tea\")}\")\n"
                    + "    let none: List<Byte> = []\n    let empty = Set(none)\n    print(\"{empty.length}\")"),
                "3 true false\n1 true\n0\n"),
        ];
        await RunRowsAsync(rows, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("range set at the C# boundary", Range_set_items_are_checked_at_entry, cancellationToken).ConfigureAwait(false);
    }

    private static async Task Range_set_items_are_checked_at_entry(CancellationToken cancellationToken)
    {
        const string Name = "setentry";
        string source = "pub type Key = Int where value >= 1 and value <= 9\n\n"
            + Intent("Counts the supplied keys.") + "pub fn count(s: Set<Key>) -> Int {\n    return s.length\n}\n\nfn main() {}\n";
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            var count = context.LoadFromStream(stream).GetType(Name)?.GetMethod("count")?.CreateDelegate<Func<AgniSet<long>, long>>()
                ?? throw new CheckFailedException("count is not callable from C#");
            var good = new AgniSet<long>(new AgniList<long>(2).Add(1).Add(9));
            var bad = new AgniSet<long>(new AgniList<long>(2).Add(1).Add(0));
            StopCapture.NotStopped(() => Check.Equal(2L, count(good), "valid members cross the boundary"));
            Check.Contains("a value does not fit Key", StopCapture.Stopped(() => count(bad)).Message);
        }
        finally
        {
            context.Unload();
        }
    }

    [Test(Smoke = true)]
    private static async Task Collection_copies_keep_their_values_after_mutation(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("orders", cancellationToken).ConfigureAwait(false);
        string smallest = await SampleAsync("smallest-float", cancellationToken).ConfigureAwait(false);
        (string Label, string Source, string Output)[] rows =
        [
            ("orders", source, "2 3 12\ntea\ncake costs 5\ntrue\n"),
            ("smallestfloat", smallest, "1.0\n1.0\n"),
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
            (
                "mutarg",
                "fn add_two(mut xs: List<Int>) {\n    mut xs.push(1)\n    mut xs.push(2)\n}\n\n"
                    + WithMain("    var xs: List<Int> = []\n    let before = xs\n    add_two(mut xs)\n    add_two(mut xs)\n    print(\"{before.length} {xs.length}\")"),
                "0 4\n"),
            (
                "listset",
                WithMain("    var xs = [1, 2, 3]\n    let before = xs\n    mut xs.set(1, 20)\n    mut xs.set(2, 30)\n    print(\"{xs} {before}\")"),
                "[1, 20, 30] [1, 2, 3]\n"),
            (
                "changeinside",
                "fn grow(mut xs: List<Int>) -> Int {\n    mut xs.push(7)\n    return xs.length\n}\n\ntype Small = Int where value <= 100\n\n"
                    + WithMain("    var xs: List<Small> = [1]\n    let saved = xs\n    var step = 1\n    mut xs.push(if step == 1 { step = 2\n 5 } else { 6 })\n    mut xs.push(xs.length * 10)\n    mut xs.set(xs.length - 1, xs[0] + 1)\n    print(\"{saved} {xs} {step}\")"),
                "[1] [1, 5, 2] 2\n"),
        ];
        await RunRowsAsync(rows, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("changes in a loop do not copy", Changes_in_a_loop_do_not_copy, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("chosen numbers do not slow a map or set", Chosen_numbers_do_not_slow_a_map_or_set, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("set versions stay apart", Set_versions_stay_apart, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("replaced values leave the memory", Replaced_values_leave_the_memory, cancellationToken).ConfigureAwait(false);
        await TestRows.RunAsync("list and map versions stay apart", List_and_map_versions_stay_apart, cancellationToken).ConfigureAwait(false);
    }

    private static async Task Changes_in_a_loop_do_not_copy(CancellationToken cancellationToken)
    {
        const string Name = "pushcopies";
        string source = "type Price = Int where value >= 0\n\nrecord Item { price: Price }\n\n"
            + "record Bag {\n    seen: Set<Int>\n    items: List<Int>\n    prices: Map<Int, Int>\n\n    mut fn put(item: Int) {\n        mut items.push(item)\n        mut items.set(0, item)\n        mut prices.set(item, 1)\n        mut prices.set(0, item)\n    }\n\n    mut fn see(item: Int) {\n        mut seen.add(item)\n    }\n}\n\nkeeper Shelf { var seen: Set<Int> }\n\n"
            + Intent("Fills and changes the collections.") + "pub fn fill(size: Int) -> Int {\n    var items: List<Item> = []\n    var prices: Map<Int, Price> = [:]\n"
            + "    for i in 0..size {\n        mut items.push(Item(price: i * 2))\n        mut items.set(i, Item(price: i * 3))\n        mut prices.set(i, i * 2)\n    }\n"
            + "    return items.length + prices.length\n}\n\n"
            + Intent("Adds to a set and removes from it.") + "pub fn seen(size: Int) -> Int {\n    var all = Set([0])\n    for i in 0..size {\n        mut all.add(i)\n    }\n"
            + "    let count = all.length\n    for i in 0..size {\n        mut all.remove(i)\n    }\n    return count + all.length\n}\n\n"
            + Intent("Adds to a set in a record.") + "pub fn bagged(size: Int) -> Int {\n    var bag = Bag(seen: Set([0]), items: [], prices: [:])\n    for i in 0..size {\n        mut bag.see(i)\n        mut bag.put(i)\n    }\n    return bag.seen.length + bag.items.length + bag.prices.length\n}\n\n"
            + Intent("Adds to a set in a keeper.") + "pub fn shelved(size: Int) -> Int {\n    let shelf = Shelf(seen: Set([0]))\n    var count = 0\n    for i in 0..size {\n        with shelf {\n            mut shelf.seen.add(i)\n            count = shelf.seen.length\n        }\n    }\n    return count\n}\n\nfn main() {}\n";
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type program = context.LoadFromStream(stream).GetType(Name) ?? throw new CheckFailedException("the program has no class");
            foreach ((string function, long itemsPerTurn) in new[] { ("fill", 2L), ("seen", 1L), ("bagged", 3L), ("shelved", 1L) })
            {
                var turns = program.GetMethod(function)?.CreateDelegate<Func<long, long>>() ?? throw new CheckFailedException(function + " is not callable from C#");
                turns(10);
                long few = BytesFor(turns, 2_000, itemsPerTurn, function);
                long many = BytesFor(turns, 8_000, itemsPerTurn, function);
                Check.True(many < few * 6, $"4 times the turns of {function} must not take much more than 4 times the memory, but {few} bytes became {many}");
            }

            static long BytesFor(Func<long, long> turns, long size, long itemsPerTurn, string function)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                Check.Equal(size * itemsPerTurn, turns(size), "every item is there: " + function);
                return GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
        finally
        {
            context.Unload();
        }
    }

    private static Task Chosen_numbers_do_not_slow_a_map_or_set(CancellationToken cancellationToken)
    {
        const int Count = 60_000;
        (string Label, Func<long, long> Key)[] keys = [("same .NET hash", static i => i * 4_294_967_297), ("high half", static i => i << 32), ("bucket size", static i => i * 156_437), ("negative", static i => -i * 4_294_967_297)];
        foreach ((string label, Func<long, long> key) in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            var map = new AgniMap<long, long>(0);
            var set = new AgniSet<long>(new AgniList<long>(0));
            for (long i = 0; i < Count; i++)
            {
                map = map.Set(key(i), i);
                set = set.Add(key(i));
                if (clock.ElapsedMilliseconds > 2_000)
                {
                    throw new CheckFailedException($"[{label}] {Count} chosen numbers must not collide: {i} took 2 seconds");
                }
            }

            Check.Equal((long)Count, map.Length, label);
            Check.Equal((long)Count, set.Length, label);
        }

        return Task.CompletedTask;
    }

    private static Task Set_versions_stay_apart(CancellationToken cancellationToken)
    {
        var random = new Random(20261225);
        var versions = new List<(AgniSet<long> Set, long[] Expected)> { (new AgniSet<long>(new AgniList<long>(0)), []) };
        for (int step = 0; step < 6_000; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (AgniSet<long> set, long[] expected) = versions[random.Next(3) == 0 ? random.Next(versions.Count) : versions.Count - 1];
            long item = random.Next(40) * 4_294_967_297;
            bool add = random.Next(2) == 0;
            AgniSet<long> changed = add ? set.Add(item) : set.Remove(item);
            long[] wanted = !add ? [.. expected.Where(x => x != item)] : expected.Contains(item) ? expected : [.. expected, item];
            versions.Add((changed, wanted));
            foreach ((AgniSet<long> kept, long[] items) in new[] { (set, expected), (changed, wanted), versions[random.Next(versions.Count)] })
            {
                AgniList<long> order = kept.Items();
                Check.Equal(string.Join(' ', items), string.Join(' ', Enumerable.Range(0, (int)order.Length).Select(order.ItemAt)), "items in order");
                Check.Equal((long)items.Length, kept.Length, "length");
                Check.True(Enumerable.Range(0, 40).All(i => kept.Contains(i * 4_294_967_297) == items.Contains(i * 4_294_967_297)), "contains agrees");
            }
        }

        return Task.CompletedTask;
    }

    private static Task Replaced_values_leave_the_memory(CancellationToken cancellationToken)
    {
        const int Turns = 2_000;
        const int Size = 20_000;
        var at = new SourceLocation("memory", 1, 1);
        var list = new AgniList<string>(0);
        var map = new AgniMap<long, string>(0);
        var set = new AgniSet<string>(new AgniList<string>(0));
        for (int i = 0; i < Turns; i++)
        {
            list = list.Push("item");
            map = map.Set(i, "item");
            set = set.Add("item " + i);
        }

        long before = GC.GetTotalMemory(forceFullCollection: true);
        string last = "item 0";
        for (int i = 0; i < Turns; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string text = new((char)('a' + (i % 26)), Size + i);
            list = list.Share().Set(0, text, at);
            map = map.Share().Set(0, text);
            set = set.Remove(last).Add(text);
            last = text;
        }

        long kept = GC.GetTotalMemory(forceFullCollection: true) - before;
        Check.True(kept < 5_000_000, $"replaced texts must be freed, but {kept} bytes stayed");
        Check.Equal((3L * Turns) + last.Length, list.Length + map.Length + set.Length + list.ItemAt(0).Length, "nothing is lost");
        return Task.CompletedTask;
    }

    private static Task List_and_map_versions_stay_apart(CancellationToken cancellationToken)
    {
        var random = new Random(20261226);
        var at = new SourceLocation("versions", 1, 1);
        long[] start = [.. Enumerable.Range(0, 50).Select(static i => (long)i)];
        var list = new AgniList<long>(0);
        var map = new AgniMap<long, long>(0);
        foreach (long i in start)
        {
            list = list.Push(i);
            map = map.Set(i, i);
        }

        var versions = new List<(AgniList<long> List, AgniMap<long, long> Map, long[] Items, KeyValuePair<long, long>[] Prices)>
        {
            (list.Share(), map.Share(), start, [.. start.Select(static i => KeyValuePair.Create(i, i))]),
        };
        for (int step = 0; step < 4_000; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var from = versions[random.Next(4) == 0 ? random.Next(versions.Count) : versions.Count - 1];
            long value = random.Next();
            int place = random.Next(from.Items.Length);
            bool push = random.Next(8) == 0;
            long key = random.Next(70);
            long[] items = push ? [.. from.Items, value] : [.. from.Items.Select((x, i) => i == place ? value : x)];
            KeyValuePair<long, long>[] prices = from.Prices.Any(p => p.Key == key)
                ? [.. from.Prices.Select(p => p.Key == key ? KeyValuePair.Create(key, value) : p)]
                : [.. from.Prices, KeyValuePair.Create(key, value)];
            versions.Add(((push ? from.List.Push(value) : from.List.Set(place, value, at)).Share(), from.Map.Set(key, value).Share(), items, prices));
            foreach (var kept in new[] { from, versions[^1], versions[random.Next(versions.Count)] })
            {
                Check.Equal(string.Join(' ', kept.Items), string.Join(' ', Enumerable.Range(0, (int)kept.List.Length).Select(kept.List.ItemAt)), "items");
                AgniList<long> keys = kept.Map.Keys();
                Check.Equal(
                    string.Join(' ', kept.Prices.Select(static p => p.Key + ":" + p.Value)),
                    string.Join(' ', Enumerable.Range(0, (int)keys.Length).Select(i => keys.ItemAt(i) + ":" + kept.Map.Value(keys.ItemAt(i)))),
                    "keys and values");
            }
        }

        return Task.CompletedTask;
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
