using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision318Tests
{
    private const string Name = "d318entry";

    private const int Deep = 100_000;

    private static readonly string Types =
        "pub type Qty = Int where value > 0\n\n"
        + "pub type Small = Qty where value < 10\n\n"
        + "pub record Line {\n    sku: Text\n    qty: Qty\n}\n\n"
        + "pub record Order {\n    qty: Small\n    rest: Order?\n}\n\n";

    private static readonly string Functions =
        Intent("Adds up the quantities of lines.") + "pub fn sum(lines: List<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + "fn quiet_sum(lines: List<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + Intent("Gives the quantity of a line.") + "pub fn count(line: Line) -> Int {\n    return line.qty\n}\n\n"
        + Intent("Counts a line through another public function.") + "pub fn relay(line: Line) -> Int {\n    return count(line)\n}\n\n"
        + Intent("Gives the first quantity of an order.") + "pub fn first(o: Order) -> Int {\n    return o.qty\n}\n\n"
        + Intent("Takes any value and gives back one.") + "pub fn handed<T>(x: T) -> Int {\n    return 1\n}\n\n"
        + "fn streamed(lines: Seq<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + Intent("Gives the quantity of a line later.") + "pub async fn later(item: Line) -> Int {\n    return item.qty\n}\n\n";

    private static readonly string Source = Types + Functions + "fn main() {\n    let line = Line(sku: \"tea\", qty: 2)\n    print(\"{count(line)}\")\n}\n";

    private static string Looping(string callee) =>
        Types + Functions
        + "fn main() {\n    var lines: List<Line> = []\n    for i in 1..21 {\n        mut lines.push(Line(sku: \"x\", qty: i))\n    }\n"
        + "    var total = 0\n    for round in 0..50 {\n        total += " + callee + "(lines)\n    }\n    print(\"{total}\")\n}\n";

    private static string StopAt(string rule, string parameter, string file = Name + ".agni")
    {
        int offset = Source.IndexOf(parameter, StringComparison.Ordinal);
        int line = Source[..offset].Count(static c => c == '\n') + 1;
        int column = offset - Source.LastIndexOf('\n', offset - 1);
        return "Agni stopped the program: a value does not fit " + rule + " at " + file + ":"
            + line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture) + "\n";
    }

    private static async Task WithProgramAsync(Action<Type> use, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(Name);
        ProgramFiles files = await kit.CompileOrFailAsync(Source, Name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(Name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            use(program.GetType(Name) ?? throw new CheckFailedException("the program has no class " + Name));
        }
        finally
        {
            context.Unload();
        }
    }

    private static object Call(Type type, string function, params object?[] arguments)
    {
        MethodInfo method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new CheckFailedException("the pub function " + function + " is not public in .NET");
        try
        {
            return method.Invoke(null, arguments)!;
        }
        catch (TargetInvocationException wrapped) when (wrapped.InnerException is { } inner)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(inner).Throw();
            throw;
        }
    }

    private static object Line(Type program, long qty) =>
        (program.GetNestedType("Line") ?? throw new CheckFailedException("the record Line is not a public .NET type")).GetConstructors().Single().Invoke(["tea", qty]);

    private static object Chain(Type program, int length, long bottom)
    {
        Type order = program.GetNestedType("Order") ?? throw new CheckFailedException("the record Order is not a public .NET type");
        ConstructorInfo made = order.GetConstructors().Single();
        Type rest = made.GetParameters()[1].ParameterType;
        object? next = Activator.CreateInstance(typeof(AgniNone<>).MakeGenericType(order));
        object current = made.Invoke([bottom, next]);
        for (int i = 1; i < length; i++)
        {
            next = Activator.CreateInstance(typeof(AgniSome<>).MakeGenericType(order), current);
            Check.True(rest.IsInstanceOfType(next), "Some(order) fits the rest field");
            current = made.Invoke([1L + (i % 9), next]);
        }

        return current;
    }

    private static CoreDataValue CoreChain(int length, long bottom)
    {
        var current = new CoreDataValue("Order", "Order", [bottom, new CoreDataValue("Option$Order", "None", [])]);
        for (int i = 1; i < length; i++)
        {
            current = new CoreDataValue("Order", "Order", [1L + (i % 9), new CoreDataValue("Option$Order", "Some", [current])]);
        }

        return current;
    }

    internal static async Task Entry_checks_distinguish_internal_and_external_calls(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("compiled internal call", An_agni_call_to_a_pub_function_skips_the_entry_checks_in_compiled_code),
            ("interpreted internal calls", An_agni_call_in_a_loop_runs_no_entry_checks_in_the_interpreter),
            ("interpreted external call", The_interpreter_still_checks_a_call_from_outside),
            ("null from .NET", A_null_from_dotnet_stops_at_the_entry_naming_its_path),
            ("null paths in maps, sets, choices and cut paths", Null_paths_in_maps_sets_choices_and_long_paths),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task An_agni_call_to_a_pub_function_skips_the_entry_checks_in_compiled_code(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                object bad = Line(program, 0);
                object good = Line(program, 2);
                Check.Equal(StopAt("Qty where value > 0", "line: Line) -> Int {\n    return line.qty"), StopCapture.Stopped(() => Call(program, "count", bad)).Message, "C# calling count with a bad line stops");
                StopCapture.NotStopped(() => Check.Equal(2L, Call(program, "relay", good), "relay calls count from Agni code with a good line"));
                Check.Equal(StopAt("Qty where value > 0", "line: Line) -> Int {\n    return count"), StopCapture.Stopped(() => Call(program, "relay", bad)).Message, "a bad line is stopped at relay's entry, not again at count's, which Agni calls skip");
            },
            cancellationToken);

    internal static async Task Public_wrappers_preserve_signatures_and_execution(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("public signature", The_pub_method_keeps_its_dotnet_signature_and_the_body_is_internal),
            ("async task signature", An_async_pub_function_checks_dotnet_callers_and_keeps_its_task),
            ("interpreter and compiled output", The_program_still_runs_the_same_both_ways),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task The_pub_method_keeps_its_dotnet_signature_and_the_body_is_internal(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                MethodInfo count = program.GetMethod("count", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new CheckFailedException("count is not public");
                Check.Equal(typeof(long), count.ReturnType, "count returns Int");
                Check.Equal(program.GetNestedType("Line"), count.GetParameters().Single().ParameterType, "count takes a Line");
                Check.Equal("line", count.GetParameters().Single().Name, "the parameter keeps its name");
                MethodInfo[] hidden = [.. program.GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Where(static m => m.Name.Contains("count", StringComparison.Ordinal))];
                Check.True(hidden.Length == 1 && hidden[0].IsAssembly, "the unchecked body of count is internal");
                Check.True(!program.GetMethods(BindingFlags.Public | BindingFlags.Static).Any(static m => m.Name.Contains("$body$", StringComparison.Ordinal)), "no body method is public");
            },
            cancellationToken);

    private static Task An_async_pub_function_checks_dotnet_callers_and_keeps_its_task(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                StopCapture.NotStopped(() => Check.Equal(2L, ((Task<long>)Call(program, "later", Line(program, 2))).GetAwaiter().GetResult(), "a good line passes"));
                Check.Equal(
                    StopAt("Qty where value > 0", "item: Line"),
                    StopCapture.Stopped(() => ((Task<long>)Call(program, "later", Line(program, 0))).GetAwaiter().GetResult()).Message,
                    "a bad line from C# stops the async call");
            },
            cancellationToken);

    private static string Refused(Type program, object given)
    {
        MethodInfo handed = program.GetMethod("handed")!.MakeGenericMethod(given.GetType());
        return StopCapture.Stopped(() => handed.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, parameters: [given], culture: null)).Message;
    }

    private static string NullAt(string path, string function, string parameter)
    {
        int offset = Source.IndexOf(parameter, StringComparison.Ordinal);
        int line = Source[..offset].Count(static c => c == '\n') + 1;
        int column = offset - Source.LastIndexOf('\n', offset - 1);
        return "Agni stopped the program: the caller gave null for " + path + " of " + function + " at " + Name + ".agni:"
            + line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture) + "\n";
    }

    private static Task A_null_from_dotnet_stops_at_the_entry_naming_its_path(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                Type lineType = program.GetNestedType("Line")!;
                Type orderType = program.GetNestedType("Order")!;
                object NullSku() => lineType.GetConstructors().Single().Invoke([null, 2L]);
                object Lines(params object?[] items)
                {
                    object list = Activator.CreateInstance(typeof(AgniList<>).MakeGenericType(lineType), [(long)items.Length])!;
                    MethodInfo add = list.GetType().GetMethod("Add")!;
                    foreach (object? item in items)
                    {
                        list = add.Invoke(list, [item])!;
                    }

                    return list;
                }

                object Order(object? rest) => orderType.GetConstructors().Single()
                    .Invoke([1L, rest is null ? null : Activator.CreateInstance(typeof(AgniSome<>).MakeGenericType(orderType), rest)]);
                (string Label, string Function, object? Argument, string Expected)[] rows =
                [
                    ("null record", "count", null, NullAt("line", "count", "line: Line) -> Int {\n    return line.qty")),
                    ("null text field", "count", NullSku(), NullAt("line.sku", "count", "line: Line) -> Int {\n    return line.qty")),
                    ("null list", "sum", null, NullAt("lines", "sum", "lines: List<Line>) -> Int {\n    var total")),
                    ("null list item", "sum", Lines(Line(program, 1), null), NullAt("lines[1]", "sum", "lines: List<Line>) -> Int {\n    var total")),
                    ("null text in a list item", "sum", Lines(NullSku()), NullAt("lines[0].sku", "sum", "lines: List<Line>) -> Int {\n    var total")),
                    ("the first of two nulls", "sum", Lines(NullSku(), NullSku()), NullAt("lines[0].sku", "sum", "lines: List<Line>) -> Int {\n    var total")),
                    ("null option field", "first", orderType.GetConstructors().Single().Invoke([1L, null]), NullAt("o.rest", "first", "o: Order")),
                    ("null deep in a chain", "first", Order(Order(Order(null))), NullAt("o.rest.value.rest.value.rest", "first", "o: Order")),
                    ("null inside Some", "first", orderType.GetConstructors().Single().Invoke([1L, Activator.CreateInstance(typeof(AgniSome<>).MakeGenericType(orderType), [null])]), NullAt("o.rest.value", "first", "o: Order")),
                ];
                foreach (var row in rows)
                {
                    (string message, int code) = StopCapture.Stopped(() => Call(program, row.Function, row.Argument));
                    Check.Equal(70, code, row.Label + ": exit code");
                    Check.Equal(row.Expected, message, row.Label);
                }

                StopCapture.NotStopped(() => Check.Equal(3L, Call(program, "sum", Lines(Line(program, 1), Line(program, 2))), "lines with no null pass"));
                Check.Contains("the caller gave x of handed: a function value cannot cross between Agni and .NET", Refused(program, (Func<long>)(static () => 1L)));
                Check.Contains("the caller gave x of handed: a sequence (Seq) cannot cross between Agni and .NET", Refused(program, GivenSequence.Of(lineType, Line(program, 1))));
            },
            cancellationToken);

    private const string PathsName = "d318paths";

    private static readonly string PathsSource =
        "pub record Item {\n    name: Text\n}\n\npub choice Shape {\n    Dot\n    Named(item: Item)\n}\n\npub record Tree {\n    kids: List<Tree>\n}\n\n"
        + Intent("Counts named items.") + "pub fn by_name(m: Map<Text, Item>) -> Int {\n    return m.length\n}\n\n"
        + Intent("Counts numbered items.") + "pub fn by_number(m: Map<Int, Item>) -> Int {\n    return m.length\n}\n\n"
        + Intent("Counts a set of tags.") + "pub fn tags(s: Set<Text>) -> Int {\n    return s.length\n}\n\n"
        + Intent("Reads a shape.") + "pub fn shape(s: Shape) -> Int {\n    return match s {\n        Dot => 0\n        Named(_) => 1\n    }\n}\n\n"
        + Intent("Reads an optional number.") + "pub fn maybe(q: Int?) -> Int {\n    return match q {\n        Some(x) => x\n        None => 0\n    }\n}\n\n"
        + Intent("Counts the children of a tree.") + "pub fn kids(t: Tree) -> Int {\n    return t.kids.length\n}\n\n"
        + "fn main() {}\n";

    private static string PathStop(string details, string parameter)
    {
        int offset = PathsSource.IndexOf(parameter, StringComparison.Ordinal);
        int line = PathsSource[..offset].Count(static c => c == '\n') + 1;
        int column = offset - PathsSource.LastIndexOf('\n', offset - 1);
        return "Agni stopped the program: " + details + " at " + PathsName + ".agni:"
            + line.ToString(CultureInfo.InvariantCulture) + ":" + column.ToString(CultureInfo.InvariantCulture) + "\n";
    }

    private static async Task Null_paths_in_maps_sets_choices_and_long_paths(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(PathsName);
        ProgramFiles files = await kit.CompileOrFailAsync(PathsSource, PathsName + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(PathsName, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type program = context.LoadFromStream(stream).GetType(PathsName) ?? throw new CheckFailedException("the program has no class " + PathsName);
            Type item = program.GetNestedType("Item")!;
            Type shape = program.GetNestedType("Shape")!;
            Type tree = program.GetNestedType("Tree")!;
            object Item(string? name) => item.GetConstructors().Single().Invoke([name]);
            object Map(Type key, params (object Key, object? Value)[] entries)
            {
                object map = Activator.CreateInstance(typeof(AgniMap<,>).MakeGenericType(key, item), [(long)entries.Length])!;
                foreach ((object k, object? v) in entries)
                {
                    map = map.GetType().GetMethod("Add")!.Invoke(map, [k, v])!;
                }

                return map;
            }

            object List(Type type, params object?[] items)
            {
                object list = Activator.CreateInstance(typeof(AgniList<>).MakeGenericType(type), [(long)items.Length])!;
                foreach (object? one in items)
                {
                    list = list.GetType().GetMethod("Add")!.Invoke(list, [one])!;
                }

                return list;
            }

            object Tree(object kids) => tree.GetConstructors().Single().Invoke([kids]);
            object deep = Tree(List(tree, [null]));
            for (int i = 1; i < 100; i++)
            {
                deep = Tree(List(tree, deep));
            }

            object cycleKids = List(tree);
            object cycle = Tree(cycleKids);
            cycleKids.GetType().GetMethod("Add")!.Invoke(cycleKids, [cycle]);
            string full = string.Concat(Enumerable.Repeat(".kids[0]", 100));
            string cut = "t" + full[..80] + "..." + full[^80..];
            string smile = char.ConvertFromUtf32(0x1F600);
            string wide = "a" + string.Concat(Enumerable.Repeat(smile, 100));
            string wideCut = "m[\"a" + string.Concat(Enumerable.Repeat(smile, 38)) + "..." + string.Concat(Enumerable.Repeat(smile, 36)) + "\"].name";
            object named = shape.GetNestedType("Named")!.GetConstructors().Single().Invoke([Item(null)]);
            (string Label, string Function, object? Argument, string Expected)[] rows =
            [
                ("map value by text key", "by_name", Map(typeof(string), ("tea", Item("t")), ("mug", Item(null))), PathStop("the caller gave null for m[\"mug\"].name of by_name", "m: Map<Text, Item>")),
                ("map value by number key", "by_number", Map(typeof(long), (3L, null)), PathStop("the caller gave null for m[3] of by_number", "m: Map<Int, Item>")),
                ("set item", "tags", new AgniSet<string>(new AgniList<string>(2).Add("a").Add(null!)), PathStop("the caller gave null for s.items[1] of tags", "s: Set<Text>")),
                ("choice case field", "shape", named, PathStop("the caller gave null for s.item.name of shape", "s: Shape")),
                ("null option", "maybe", null, PathStop("the caller gave null for q of maybe", "q: Int?")),
                ("cut keeps surrogate pairs whole", "by_name", Map(typeof(string), (wide, Item(null))), PathStop("the caller gave null for " + wideCut + " of by_name", "m: Map<Text, Item>")),
                ("long path is cut", "kids", deep, PathStop("the caller gave null for " + cut + " of kids", "t: Tree")),
                ("value that contains itself", "kids", cycle, PathStop("the caller gave a value that contains itself for t.kids[0] of kids", "t: Tree")),
                ("map keys that become the same Text", "by_name", Map(typeof(string), ("\uD800", Item("a")), ("\uFFFD", Item("b"))), PathStop("the caller gave a map with two keys that are the same Text after repairing lone surrogates for m of by_name", "m: Map<Text, Item>")),
                ("map keys the other way round", "by_name", Map(typeof(string), ("\uFFFD", Item("b")), ("\uD800", Item("a"))), PathStop("the caller gave a map with two keys that are the same Text after repairing lone surrogates for m of by_name", "m: Map<Text, Item>")),
                ("set items that become the same Text", "tags", new AgniSet<string>(new AgniList<string>(2).Add("\uD800").Add("\uFFFD")), PathStop("the caller gave a set with two items that are the same Text after repairing lone surrogates for s of tags", "s: Set<Text>")),
            ];
            foreach (var row in rows)
            {
                (string message, int code) = StopCapture.Stopped(() => Call(program, row.Function, row.Argument));
                Check.Equal(70, code, row.Label + ": exit code");
                Check.Equal(row.Expected, message, row.Label);
            }

            StopCapture.NotStopped(() => Check.Equal(4L, Call(program, "maybe", new AgniSome<long>(4L)), "Some(4) passes"));
            StopCapture.NotStopped(() => Check.Equal(0L, Call(program, "maybe", new AgniNone<long>()), "AgniNone passes as None"));
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task An_agni_call_in_a_loop_runs_no_entry_checks_in_the_interpreter(CancellationToken cancellationToken)
    {
        CoreKit.Run checkedRun = await CoreKit.RunAsync(Looping("sum"), cancellationToken).ConfigureAwait(false);
        CoreKit.Run quietRun = await CoreKit.RunAsync(Looping("quiet_sum"), cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(checkedRun);
        CoreKit.Finished(quietRun);
        Check.Equal("10500\n", checkedRun.Output, "the pub sum adds up");
        Check.Equal(quietRun.Result.Steps, checkedRun.Result.Steps, "calling the pub sum from Agni takes exactly the steps of the same function without pub");
    }

    private static async Task The_interpreter_still_checks_a_call_from_outside(CancellationToken cancellationToken)
    {
        CoreRunResult bad = await CoreKit.CallAsync(Source, "count", [new CoreDataValue("Line", "Line", ["tea", 0L])], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, bad.Outcome, "a bad record from outside stops");
        Check.Contains("a value does not fit Qty where value > 0 at ", bad.StopMessage ?? string.Empty);
    }

    internal static async Task Deep_entry_checks_do_not_call_other_check_helpers(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("compiled deep chain", A_chain_one_hundred_thousand_deep_from_dotnet_is_checked_without_overflow),
            ("interpreted deep chain", A_chain_one_hundred_thousand_deep_is_checked_in_the_interpreter),
            ("lowered helpers", The_check_helper_calls_no_other_check_helper),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task A_chain_one_hundred_thousand_deep_from_dotnet_is_checked_without_overflow(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                StopCapture.NotStopped(() => Check.Equal(1L + ((Deep - 1) % 9), Call(program, "first", Chain(program, Deep, 5)), "a good deep chain passes"));
                Check.Equal(
                    StopAt("Small where value < 10", "o: Order"),
                    StopCapture.Stopped(() => Call(program, "first", Chain(program, Deep, 12))).Message,
                    "a bad value at the very bottom stops with the message of the first rule that breaks");
                Check.Equal(
                    StopAt("Qty where value > 0", "o: Order"),
                    StopCapture.Stopped(() => Call(program, "first", Chain(program, Deep, -3))).Message,
                    "the parent rule breaks first when both break");
            },
            cancellationToken);

    private static async Task A_chain_one_hundred_thousand_deep_is_checked_in_the_interpreter(CancellationToken cancellationToken)
    {
        CoreRunResult good = await CoreKit.CallAsync(Source, "first", [CoreChain(Deep, 5)], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, good.Outcome, "a good deep chain passes. " + good.StopMessage);
        CoreRunResult bad = await CoreKit.CallAsync(Source, "first", [CoreChain(Deep, 12)], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, bad.Outcome, "a bad value at the bottom stops. " + bad.StopMessage);
        Check.Contains(StopAt("Small where value < 10", "o: Order", "core.agni")["Agni stopped the program: ".Length..].TrimEnd('\n'), bad.StopMessage ?? string.Empty);
    }

    private static async Task The_check_helper_calls_no_other_check_helper(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Source, Name + ".agni");
        CoreFunction[] helpers = [.. program.Functions.Where(static f => f.Name.StartsWith(CoreDataNames.FitsPrefix, StringComparison.Ordinal))];
        Check.True(helpers.Length > 0, "the program has entry check helpers");
        foreach (CoreFunction helper in helpers)
        {
            string printed = CorePrinter.Print(helper);
            Check.True(!printed[printed.IndexOf('\n', StringComparison.Ordinal)..].Contains(CoreDataNames.FitsPrefix, StringComparison.Ordinal), helper.Name + " walks with a work list, not by calling a helper: " + printed);
        }
    }

    private static Task The_program_still_runs_the_same_both_ways(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(Name, Looping("sum"), "10500\n", 0, null, cancellationToken);
}
