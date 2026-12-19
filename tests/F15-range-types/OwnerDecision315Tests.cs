using System.Reflection;
using System.Runtime.Loader;
using Agni.Core;
using Agni.Emit;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.RuntimeChecks;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision315Tests
{
    private const string Name = "d315entry";

    private static readonly string Source =
        "type Qty = Int where value > 0\n\n"
        + "record Line {\n    sku: Text\n    qty: Qty\n}\n\n"
        + "choice Pick {\n    One(q: Qty)\n    Two(w: Int)\n}\n\n"
        + Intent("Gives the quantity of a line.") + "pub fn count(line: Line) -> Int {\n    return line.qty\n}\n\n"
        + Intent("Shares 100 among the quantity of a line.") + "pub fn share(line: Line) -> Int {\n    return 100 / line.qty\n}\n\n"
        + Intent("Adds up the quantities of lines.") + "pub fn sum(lines: List<Line>) -> Int {\n    var total = 0\n    for line in lines {\n        total += line.qty\n    }\n    return total\n}\n\n"
        + Intent("Gives a quantity or zero.") + "pub fn maybe(q: Qty?) -> Int {\n    return match q {\n        Some(n) => n\n        None => 0\n    }\n}\n\n"
        + Intent("Gives a picked quantity.") + "pub fn pick(p: Pick) -> Int {\n    return match p {\n        One(q) => q\n        Two(w) => w\n    }\n}\n\n"
        + Intent("Gives a quantity.") + "pub fn plain(q: Qty) -> Int {\n    return q\n}\n\n"
        + "fn hidden(line: Line) -> Int {\n    return line.qty\n}\n\n"
        + "fn main() {\n    let line = Line(sku: \"tea\", qty: 2)\n    print(\"{count(line)} {share(line)} {sum([line])} {maybe(Some(3))} {pick(One(q: 4))} {plain(5)} {hidden(line)}\")\n}\n";

    private static string Stop(int line, int column) =>
        "Agni stopped the program: a value does not fit Qty where value > 0 at " + Name + ".agni:" + line.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ":" + column.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n";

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

    private static object Line(Type program, string sku, long qty)
    {
        Type line = program.GetNestedType("Line") ?? throw new CheckFailedException("the record Line is not a public .NET type");
        ConstructorInfo made = line.GetConstructors().Single();
        return made.Invoke([sku, qty]);
    }

    private static string Stopped(Action action) => StopCapture.Stopped(action).Message;

    [Test]
    private static async Task Dotnet_entry_checks_follow_nested_argument_types(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("record arguments", Public_functions_check_record_arguments_from_dotnet),
            ("containers and plain values", Lists_optionals_choices_and_plain_values_are_checked_at_entry),
            ("nested and recursive arguments", Nested_records_results_and_recursive_types_are_followed_at_any_depth),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task Public_functions_check_record_arguments_from_dotnet(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                (string Function, long GoodQuantity, long Expected, int Line, int Column, string StopContext)[] cases =
                [
                    ("count", 2, 2, 14, 14, "the call stops at the parameter with the range message"),
                    ("share", 4, 25, 19, 14, "the entry check stops the call before the division can see 0"),
                ];
                foreach (var row in cases)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StopCapture.NotStopped(() => Check.Equal(row.Expected, Call(program, row.Function, Line(program, "tea", row.GoodQuantity)), row.Function + ": a good record passes"));
                    string message = Stopped(() => Call(program, row.Function, Line(program, "tea", 0)));
                    Check.Equal(Stop(row.Line, row.Column), message, row.Function + ": " + row.StopContext);
                }
            },
            cancellationToken);

    [Test]
    private static async Task Public_entry_checks_are_emitted_and_support_proofs(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("proved division", The_division_on_a_record_field_in_a_pub_function_is_proved),
            ("public entry only", Only_pub_functions_get_entry_checks),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task The_division_on_a_record_field_in_a_pub_function_is_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = ProvedKit.Verify(Source, cancellationToken);
        OverflowVerdict divide = ProvedKit.Overflows(report, "share").Single();
        Check.True(divide.Proved, "100 / line.qty is proved from the rule of Qty: " + divide.Reason);
    }

    private static Task Lists_optionals_choices_and_plain_values_are_checked_at_entry(CancellationToken cancellationToken) =>
        WithProgramAsync(
            program =>
            {
                Type line = program.GetNestedType("Line")!;
                Type listType = typeof(AgniList<>).MakeGenericType(line);
                object good = Activator.CreateInstance(listType, 2L)!;
                MethodInfo add = listType.GetMethod("Add")!;
                add.Invoke(good, [Line(program, "a", 1)]);
                add.Invoke(good, [Line(program, "b", 2)]);
                StopCapture.NotStopped(() => Check.Equal(3L, Call(program, "sum", good), "a list of good records passes"));
                object bad = Activator.CreateInstance(listType, 2L)!;
                add.Invoke(bad, [Line(program, "a", 1)]);
                add.Invoke(bad, [Line(program, "b", -4)]);
                Check.Equal(Stop(24, 12), Stopped(() => Call(program, "sum", bad)), "a list with one bad record stops");
                StopCapture.NotStopped(() => Check.Equal(3L, Call(program, "maybe", new AgniSome<long>(3)), "Some(3) passes"));
                StopCapture.NotStopped(() => Check.Equal(0L, Call(program, "maybe", new AgniNone<long>()), "None passes"));
                Check.Equal(Stop(33, 14), Stopped(() => Call(program, "maybe", new AgniSome<long>(0))), "Some(0) stops");
                Type one = program.GetNestedType("Pick")!.GetNestedType("One") ?? throw new CheckFailedException("the case One is not a public .NET type");
                Type two = program.GetNestedType("Pick")!.GetNestedType("Two")!;
                StopCapture.NotStopped(() => Check.Equal(-7L, Call(program, "pick", two.GetConstructors().Single().Invoke([-7L])), "Two(w: -7) passes: w has no rule"));
                Check.Equal(Stop(41, 13), Stopped(() => Call(program, "pick", one.GetConstructors().Single().Invoke([-7L]))), "One(q: -7) stops");
                Check.Equal(Stop(49, 14), Stopped(() => Call(program, "plain", -1L)), "a plain Qty parameter stops too");
            },
            cancellationToken);

    [Test]
    private static async Task Public_entry_checks_preserve_runtime_behavior(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("interpreter entry", The_interpreter_checks_pub_entry_the_same_way),
            ("interpreter and compiled output", The_program_still_runs_the_same_both_ways),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task The_interpreter_checks_pub_entry_the_same_way(CancellationToken cancellationToken)
    {
        CoreRunResult good = await CoreKit.CallAsync(Source, "count", [new CoreDataValue("Line", "Line", ["tea", 2L])], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, good.Outcome, "a good record passes. " + good.StopMessage);
        CoreRunResult bad = await CoreKit.CallAsync(Source, "count", [new CoreDataValue("Line", "Line", ["tea", 0L])], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Stopped, bad.Outcome, "a bad record stops");
        Check.Contains("a value does not fit Qty where value > 0 at ", bad.StopMessage ?? string.Empty);
        CoreRunResult hidden = await CoreKit.CallAsync(Source, "hidden", [new CoreDataValue("Line", "Line", ["tea", 0L])], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, hidden.Outcome, "a non-pub function has no entry check: Agni callers pass checked values. " + hidden.StopMessage);
    }

    private static async Task Only_pub_functions_get_entry_checks(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Source, Name + ".agni");
        Check.True(program.FindFunction("count")!.EntryChecks.Count > 0, "count is pub and checks its record");
        Check.True(program.FindFunction("plain")!.EntryChecks.Count > 0, "plain is pub and checks its Qty");
        Check.Equal(0, program.FindFunction("hidden")!.EntryChecks.Count, "hidden is not pub");
        Check.Equal(0, program.FindFunction("main")!.EntryChecks.Count, "main takes nothing");
    }

    private static async Task Nested_records_results_and_recursive_types_are_followed_at_any_depth(CancellationToken cancellationToken)
    {
        string source =
            "type Qty = Int where value > 0\n\n"
            + "type Small = Qty where value < 10\n\n"
            + "record Line {\n    qty: Small\n}\n\n"
            + "record Order {\n    line: Line\n    rest: Order?\n}\n\n"
            + Intent("Counts an order.") + "pub fn depth(o: Order) -> Int {\n    return o.line.qty\n}\n\n"
            + Intent("Reads a result.") + "pub fn got(r: Result<Qty, Text>) -> Int {\n    return match r {\n        Ok(n) => n\n        Err(why) => 0\n    }\n}\n";
        static CoreDataValue Order(long qty, CoreDataValue? rest) =>
            new("Order", "Order", [new CoreDataValue("Line", "Line", [qty]), rest is null ? new CoreDataValue("Option$Order", "None", []) : new CoreDataValue("Option$Order", "Some", [rest])]);
        CoreRunResult good = await CoreKit.CallAsync(source, "depth", [Order(1, Order(2, Order(9, null)))], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, good.Outcome, "a good chain of orders passes. " + good.StopMessage);
        CoreRunResult deep = await CoreKit.CallAsync(source, "depth", [Order(1, Order(2, Order(12, null)))], cancellationToken).ConfigureAwait(false);
        Check.Contains("a value does not fit Small where value < 10 at ", deep.StopMessage ?? string.Empty);
        CoreRunResult parent = await CoreKit.CallAsync(source, "depth", [Order(1, Order(-2, null))], cancellationToken).ConfigureAwait(false);
        Check.Contains("a value does not fit Qty where value > 0 at ", parent.StopMessage ?? string.Empty);
        CoreRunResult ok = await CoreKit.CallAsync(source, "got", [new CoreDataValue("Result$Qty$Text", "Ok", [0L])], cancellationToken).ConfigureAwait(false);
        Check.Contains("a value does not fit Qty where value > 0 at ", ok.StopMessage ?? string.Empty);
        CoreRunResult err = await CoreKit.CallAsync(source, "got", [new CoreDataValue("Result$Qty$Text", "Err", ["no"])], cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, err.Outcome, "Err passes. " + err.StopMessage);
    }

    private static Task The_program_still_runs_the_same_both_ways(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(Name, Source, "2 50 2 3 4 5 2\n", 0, null, cancellationToken);
}
