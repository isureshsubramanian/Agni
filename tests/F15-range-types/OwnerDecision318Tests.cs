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
        "type Qty = Int where value > 0\n\n"
        + "type Small = Qty where value < 10\n\n"
        + "record Line {\n    sku: Text\n    qty: Qty\n}\n\n"
        + "record Order {\n    qty: Small\n    rest: Order?\n}\n\n";

    private static readonly string Functions =
        Intent("Adds up the quantities of lines.") + "pub fn sum(lines: List<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + "fn quiet_sum(lines: List<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + Intent("Gives the quantity of a line.") + "pub fn count(line: Line) -> Int {\n    return line.qty\n}\n\n"
        + Intent("Counts the line a maker gives.") + "pub fn relay(make: fn() -> Line) -> Int {\n    return count(make())\n}\n\n"
        + Intent("Gives the first quantity of an order.") + "pub fn first(o: Order) -> Int {\n    return o.qty\n}\n\n"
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

    private static Func<T> Returning<T>(T value) => () => value;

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

    [Test]
    private static async Task Entry_checks_distinguish_internal_and_external_calls(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("compiled internal call", An_agni_call_to_a_pub_function_skips_the_entry_checks_in_compiled_code),
            ("interpreted internal calls", An_agni_call_in_a_loop_runs_no_entry_checks_in_the_interpreter),
            ("interpreted external call", The_interpreter_still_checks_a_call_from_outside),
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
                MethodInfo returning = typeof(OwnerDecision318Tests).GetMethod(nameof(Returning), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(program.GetNestedType("Line")!);
                object maker = returning.Invoke(null, [bad])!;
                object good = returning.Invoke(null, [Line(program, 2)])!;
                Check.Equal(StopAt("Qty where value > 0", "line: Line) -> Int {\n    return line.qty"), StopCapture.Stopped(() => Call(program, "count", bad)).Message, "C# calling count with a bad line stops");
                StopCapture.NotStopped(() => Check.Equal(2L, Call(program, "relay", good), "relay calls count from Agni code with a good line"));
                Check.Equal(StopAt("Qty where value > 0", "make()"), StopCapture.Stopped(() => Call(program, "relay", maker)).Message, "the line make gives back is checked where relay calls make (D-364), not by count's entry check, which Agni calls skip");
            },
            cancellationToken);

    [Test]
    private static async Task Public_wrappers_preserve_signatures_and_execution(CancellationToken cancellationToken)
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

    [Test]
    private static async Task Deep_entry_checks_do_not_call_other_check_helpers(CancellationToken cancellationToken)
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
