using Agni.Core;
using Agni.Fallbacks;
using Agni.TestRunner;
using static Agni.Tests.Tested.GeneratedKit;

namespace Agni.Tests.Tested;

internal static class BrokenFunctionTests
{
    [Test(Smoke = true)]
    private static Task Generated_tests_find_faults(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("numeric faults", Generated_tests_find_numeric_faults),
                ("record", A_wrong_branch_on_a_record_is_caught),
                ("choice", A_wrong_branch_on_a_choice_is_caught),
                ("collection counts", Wrong_collection_counts_are_caught),
                ("last match returned instead of first", static async token =>
                {
                    const string source = """
                        fn first(items: List<Int>, wanted: Int) -> Int {
                            var i = 0
                            for item in items {
                                if item == wanted { return i }
                                i += 1
                            }
                            return -1
                        }

                        fn last(items: List<Int>, wanted: Int) -> Int {
                            var i = 0
                            var found = -1
                            for item in items {
                                if item == wanted { found = i }
                                i += 1
                            }
                            return found
                        }

                        fn find(items: List<Int>, wanted: Int) -> Int
                            requires items.length == 5
                            ensures result == first(items, wanted)
                        { return last(items, wanted) }

                        fn find_last(items: List<Int>, wanted: Int) -> Int
                            requires items.length == 5
                            ensures result == last(items, wanted)
                        { return first(items, wanted) }
                        """;
                    var options = Options with { Inputs = 12 };
                    GeneratedReport report = await RunAsync(source, token, options).ConfigureAwait(false);
                    GeneratedFunctionReport broken = Caught(report, "find", "ensures result == first(items, wanted)");
                    Caught(report, "find_last", "ensures result == last(items, wanted)");
                    GeneratedFunctionReport repeated = Caught(await RunAsync(source, token, options).ConfigureAwait(false),
                        "find", "ensures result == first(items, wanted)");
                    Check.Equal(broken.Call, repeated.Call, "the generated call is repeatable");
                    Check.Equal(broken.InputsTried, repeated.InputsTried, "the same input finds the fault");
                    Check.Equal(CoreRunOutcome.Stopped, (await RunSavedAsync(source, broken, token).ConfigureAwait(false)).Outcome,
                        "the saved test repeats the failure");
                }),
                ("two matches of a text with a fixed length", static async token =>
                {
                    const string source = """
                        fn count_matches(items: List<Text>, wanted: Text) -> Int
                            requires items.length == 5 and wanted.length == 3
                            ensures result != 2
                        {
                            var hits = 0
                            for item in items {
                                if item == wanted { hits += 1 }
                            }
                            return hits
                        }
                        """;
                    foreach (ulong seed in new ulong[] { 1, 7, 91 })
                    {
                        Caught(await RunAsync(source, token, Options with { Seed = seed }).ConfigureAwait(false), "count_matches", "ensures result != 2");
                    }
                }),
                ("positions of repeated items without a lookup argument", static async token =>
                {
                    string source = string.Join("\n\n", Enumerable.Range(0, 3).Select(start => $$"""
                        fn pair_{{start}}(items: List<Text>) -> Bool
                            requires items.length == 4
                            ensures not result
                        {
                            return items[{{start}}] == items[{{start + 1}}]
                        }
                        """));
                    GeneratedReport report = await RunAsync(source, token, Options with { Inputs = 12 }).ConfigureAwait(false);
                    for (int start = 0; start < 3; start++)
                    {
                        Caught(report, "pair_" + start, "ensures not result");
                    }
                }),
                ("optional", An_absent_value_handled_wrongly_is_caught),
                ("mut calls", A_broken_mut_parameter_and_record_mut_fn_are_caught_and_their_call_keeps_mut),
            ], cancellationToken);

    private static async Task Generated_tests_find_numeric_faults(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Message, Action<GeneratedFunctionReport> CheckInput)[] cases =
        [
            ("last_index",
                "fn last_index(count: Int) -> Int\n    requires count >= 1 and count <= 1000\n    ensures result >= 0 and result < count\n{\n    return count\n}\n",
                "last_index broke its promise ensures result >= 0 and result < count at gen.agni:5:5",
                static broken =>
                {
                    Check.Equal("count", broken.FailingInput.Single().Name, "the input is named by its parameter");
                    Check.Equal("last_index(" + broken.FailingInput.Single().Text + ")", broken.Call, "the call that fails");
                }),
            ("magnitude",
                "fn magnitude(x: Int) -> Int\n    requires x > -1000000 and x < 1000000\n    ensures result >= 0\n{\n    if x < 0 {\n        return x\n    }\n    return x\n}\n",
                "magnitude broke its promise ensures result >= 0",
                static broken =>
                {
                    Check.True(broken.FailingInput.Single().Text.StartsWith('-'), "the failing input is negative: " + broken.FailingInput.Single().Text);
                }),
            ("next",
                "fn next(x: Int) -> Int\n    requires x >= 0\n    ensures result > x\n{\n    return x + 1\n}\n",
                "whole-number overflow in 9223372036854775807 + 1",
                static broken =>
                {
                    Check.Equal("9223372036854775807", broken.FailingInput.Single().Text, "the edge value");
                }),
            ("as_qty",
                "type Qty = Int where value > 0\nfn as_qty(x: Int) -> Qty\n    requires x <= 0\n{\n    return x\n}\n",
                "a value does not fit Qty where value > 0",
                static broken => Check.Equal("x", broken.FailingInput.Single().Name)),
            ("under_limit",
                "type Qty = Int where value > 0\nfn take(q: Qty) -> Int { return q }\nfn under_limit(x: Int) -> Int\n    requires x <= 0\n    requires take(x) <= 10\n{\n    return x\n}\n",
                "a value does not fit Qty where value > 0",
                static broken => Check.Equal("x", broken.FailingInput.Single().Name)),
            ("twice",
                "fn twice(x: Int) -> Int\n    ensures result == x * 2\n{\n    return x + x\n}\n",
                "whole-number overflow",
                static broken =>
                {
                    Check.Equal(1, broken.FailingInput.Count, "one input");
                }),
        ];

        foreach (var row in cases)
        {
            try
            {
                GeneratedReport report = await RunAsync(row.Source, cancellationToken).ConfigureAwait(false);
                row.CheckInput(Caught(report, row.Name, row.Message));
            }
            catch (Exception error) when (error is CheckFailedException or InvalidOperationException)
            {
                throw new CheckFailedException(row.Name + ": " + error.Message, error);
            }
        }
    }

    private static async Task A_wrong_branch_on_a_record_is_caught(CancellationToken cancellationToken)
    {
        const string source =
            "record Item {\n    price: Int\n    count: Int\n}\n\n"
            + "fn total(item: Item) -> Int\n    requires item.price >= 0 and item.price <= 1000 and item.count >= 0 and item.count <= 1000\n    ensures result == item.price * item.count\n{\n"
            + "    if item.count > 5 {\n        return item.price * 5\n    }\n    return item.price * item.count\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "total", "total broke its promise ensures result == item.price * item.count");
        Check.True(broken.FailingInput.Single().Text.StartsWith("Item(price: ", StringComparison.Ordinal), "a record input is written as Agni code: " + broken.FailingInput.Single().Text);
    }

    private static async Task A_wrong_branch_on_a_choice_is_caught(CancellationToken cancellationToken)
    {
        const string source =
            "choice Shape { Circle(radius: Int), Square(side: Int), Dot }\n\n"
            + "fn corners(shape: Shape) -> Int {\n    match shape {\n        Square(_) => return 4\n        else => return 0\n    }\n}\n\n"
            + "fn corners_fast(shape: Shape) -> Int\n    ensures result == corners(shape)\n{\n    match shape {\n        Circle(_) => return 0\n        else => return 4\n    }\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "corners_fast", "corners_fast broke its promise ensures result == corners(shape)");
        Check.Equal("Dot", broken.FailingInput.Single().Text, "the case without fields is the only one that fails");
        Check.True(report.Functions.All(static f => f.Name != "corners"), "a function without ensures gets no generated tests");
    }

    private static async Task Wrong_collection_counts_are_caught(CancellationToken cancellationToken)
    {
        const string source =
            "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    if xs.length > 3 {\n        return 3\n    }\n    return xs.length\n}\n\n"
            + "fn key_count(prices: Map<Text, Int>) -> Int\n    ensures result == prices.length\n{\n    if prices.length > 2 {\n        return 2\n    }\n    return prices.length\n}\n\n"
            + "type Key = Int where value >= 1 and value <= 9\n\n"
            + "fn set_count(mut items: Set<Byte>) -> Int\n    ensures result == items.length + 1\n{\n    return items.length\n}\n\n"
            + "fn owned_count(owned items: Set<Key>) -> Int\n    requires items.length > 0\n    ensures result == 0\n{\n    return items.length\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport list = Caught(report, "count", "count broke its promise ensures result == xs.length");
        Check.True(list.FailingInput.Single().Text.Count(static c => c == ',') >= 3, "more than three items: " + list.FailingInput.Single().Text);
        GeneratedFunctionReport map = Caught(report, "key_count", "key_count broke its promise ensures result == prices.length");
        Check.True(map.FailingInput.Single().Text.Contains("\": ", StringComparison.Ordinal), "a map is written as Agni code: " + map.FailingInput.Single().Text);
        GeneratedFunctionReport set = Caught(report, "set_count", "set_count broke its promise ensures result == items.length + 1");
        Check.Equal("Set([])", set.FailingInput.Single().Text, "the set shrinks to an empty set");
        Check.Equal(CoreRunOutcome.Stopped, (await RunSavedAsync(source, set, cancellationToken).ConfigureAwait(false)).Outcome, "the saved set call repeats the failure");
        GeneratedFunctionReport owned = Caught(report, "owned_count", "owned_count broke its promise ensures result == 0");
        string shown = owned.FailingInput.Single().Text;
        Check.True(shown.StartsWith("Set([", StringComparison.Ordinal) && shown != "Set([])", shown);
        Check.Equal("var items: Set<Key> = " + shown, owned.Setup.Single(), "the range annotation is present");
        Check.Equal("owned_count(owned items)", owned.Call, "the saved call transfers ownership");
        CoreRunResult again = await RunSavedAsync(source, owned, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, again.Outcome, "the saved owned set call fails");
        Check.Contains("owned_count broke its promise ensures result == 0", again.StopMessage!);
    }

    private static async Task An_absent_value_handled_wrongly_is_caught(CancellationToken cancellationToken)
    {
        const string source =
            "fn present(found: Int?) -> Int\n    ensures result == 0 or result == 1\n{\n    match found {\n        Some(_) => return 1\n        None => return 2\n    }\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport broken = Caught(report, "present", "present broke its promise ensures result == 0 or result == 1");
        Check.Equal("None", broken.FailingInput.Single().Text, "the absent value");
    }

    private static async Task A_broken_mut_parameter_and_record_mut_fn_are_caught_and_their_call_keeps_mut(CancellationToken cancellationToken)
    {
        const string source =
            "record HTTPCounter {\n    hits: Int\n\n    mut fn hit()\n        requires hits >= 0 and hits < 1000\n        ensures hits == old(hits) + 1\n    {\n        hits += 2\n    }\n}\n\n"
            + "record IN {\n    hits: Int\n\n    mut fn hit()\n        requires hits >= 0 and hits < 1000\n        ensures hits == old(hits) + 1\n    {\n        hits += 2\n    }\n}\n\n"
            + "fn bump(mut x: Int)\n    requires x >= 0 and x < 1000\n    ensures x == old(x) + 1\n{\n    x += 2\n}\n";
        GeneratedReport report = await RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport bump = Caught(report, "bump", "bump broke its promise ensures x == old(x) + 1");
        Check.Equal("bump(mut x)", bump.Call, "the call");
        Check.Equal("var x = " + bump.FailingInput.Single().Text, bump.Setup.Single(), "the value is set up first");
        GeneratedFunctionReport hit = Caught(report, "HTTPCounter.hit", "HTTPCounter.hit broke its promise ensures hits == old(hits) + 1");
        Check.Equal("mut http_counter.hit()", hit.Call, "the record's call");
        Check.Equal("http_counter", hit.FailingInput.Single().Name, "the record is named after its type, with a run of capitals kept as one word");
        Check.Equal(CoreRunOutcome.Stopped, (await RunSavedAsync(source, hit, cancellationToken).ConfigureAwait(false)).Outcome, "the saved test fails");
        GeneratedFunctionReport reserved = Caught(report, "IN.hit", "IN.hit broke its promise ensures hits == old(hits) + 1");
        Check.Equal("mut in_value.hit()", reserved.Call, "a receiver name that would be a reserved word gets a suffix");
        Check.Equal(CoreRunOutcome.Stopped, (await RunSavedAsync(source, reserved, cancellationToken).ConfigureAwait(false)).Outcome, "the saved test with a suffixed receiver compiles and fails");
        Check.Equal(CoreRunOutcome.Stopped, (await RunSavedAsync(source, bump, cancellationToken).ConfigureAwait(false)).Outcome, "the saved test fails");
    }

    [Test]
    private static async Task A_saved_test_of_every_kind_of_value_compiles_and_fails_again(CancellationToken cancellationToken)
    {
        const string source =
            "choice Shape { Circle(radius: Float), Dot }\n\n"
            + "record Box {\n    label: Text\n    shape: Shape\n}\n\n"
            + "type Small = Int where value >= 1 and value <= 9\n\n"
            + "fn weigh(a: Float, t: Text, prices: Map<Text, Int>, found: Int?, b: Byte, boxes: List<Box>, flag: Bool, s: Set<Byte>, mut m: Map<Small, Int>) -> Int\n"
            + "    requires s.length > 0 and m.length > 0\n    ensures result == 0\n{\n    return 1\n}\n";
        for (ulong seed = 1; seed <= 25; seed++)
        {
            GeneratedReport report = await RunAsync(source, cancellationToken, Options with { Seed = seed }).ConfigureAwait(false);
            GeneratedFunctionReport broken = Caught(report, "weigh", "weigh broke its promise ensures result == 0");
            Check.True(broken.FailingInput.Single(static i => i.Name == "s").Text != "Set([])", "the saved Set is nonempty");
            string map = broken.FailingInput.Single(static i => i.Name == "m").Text;
            Check.True(map != "[:]", "the saved Map is nonempty");
            Check.Equal("var m: Map<Small, Int> = " + map, broken.Setup.Single(), "the saved Map keeps its key type");
            CoreRunResult again = await RunSavedAsync(source, broken, cancellationToken).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, again.Outcome, "seed " + seed + ": " + broken.Call);
            Check.Contains("weigh broke its promise ensures result == 0", again.StopMessage!);
        }
    }

}
