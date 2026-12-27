using System.Reflection;
using Agni.Core;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Ownership.OwnershipKit;

namespace Agni.Tests.Ownership;

internal static class OwnershipRunTests
{
    [Test(Smoke = true)]
    private static async Task The_order_example_changes_in_place_and_hands_over_the_same_both_ways(CancellationToken cancellationToken)
    {
        string source = await OwnershipSampleAsync("order", cancellationToken).ConfigureAwait(false);
        await RunsAsync(
            "order",
            source,
            "Order(lines: 0, total: 0, note: \"\")\nOrder(lines: 2, total: 700, note: \"with tip\")\nOrder(lines: 2, total: 700, note: \"archived\")\n",
            cancellationToken).ConfigureAwait(false);
    }

    [Test(Smoke = true)]
    private static Task Mut_calls_write_back_in_both_execution_modes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parameters", Mut_parameters_write_back_through_calls),
                ("receivers and fields", Mut_calls_write_back_to_receivers_and_record_fields),
                ("evaluation order", Mut_calls_follow_expression_and_control_flow_order),
            ], cancellationToken);

    private static async Task Mut_parameters_write_back_through_calls(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("simple",
             "fn change(mut n: Int, mut x: Float, mut flag: Bool, mut word: Text, mut b: Byte) {\n    n += 1\n    x *= 2.0\n    flag = not flag\n    word = \"{word}!\"\n    b = 7\n}\n\n"
             + "fn main() {\n    var n = 1\n    var x = 1.5\n    var flag = false\n    var word = \"hi\"\n    var b: Byte = 1\n"
             + "    change(mut n, mut x, mut flag, mut word, mut b)\n    print(\"{n} {x} {flag} {word} {b}\")\n}\n",
             "2 3.0 true hi! 7\n"),
            ("chain",
             "fn inner(mut n: Int) {\n    n += 1\n}\n\nfn outer(mut n: Int) {\n    inner(mut n)\n    inner(mut n)\n    n *= 10\n}\n\n"
             + "fn main() {\n    var n = 1\n    outer(mut n)\n    print(\"{n}\")\n}\n",
             "30\n"),
            ("a borrowed list or map handed on with owned",
             "fn grow(owned xs: List<Int>) -> Int {\n    mut xs.push(9)\n    return xs.length\n}\n\nfn pass_on(xs: List<Int>) -> Int {\n    return grow(owned xs)\n}\n\nfn add(owned m: Map<Text, Int>) -> Int {\n    mut m.set(\"x\", 9)\n    return m.length\n}\n\nfn pass_map(m: Map<Text, Int>) -> Int {\n    return add(owned m)\n}\n\nfn main() {\n    let a = [1, 2]\n    let m = [\"y\": 1]\n    print(\"{pass_on(a)} {a} {pass_map(m)} {m.length}\")\n}\n",
             "3 [1, 2] 2 1\n"),
            ("two lists changed inside assert",
             "fn put(mut xs: List<Int>, n: Int) -> Int {\n    mut xs.push(n)\n    return xs.length\n}\n\nfn main() {\n    var a = [1]\n    let before = a\n    var b = [2]\n    assert put(mut a, 7) == 2\n    assert put(mut b, 7) == 2\n    print(\"{before} {a} {b}\")\n}\n",
             "[1] [1, 7] [2, 7]\n"),
            ("one list given plain and owned in one call",
             "fn both(a: List<Int>, owned b: List<Int>) -> Int {\n    mut b.push(9)\n    return a.length\n}\n\nfn main() {\n    let a = [1, 2]\n    print(\"{both(a, owned a)}\")\n}\n",
             "2\n"),
            ("passon",
             Order + "fn add_line(mut order: Order, cents: Int) {\n    order.total += cents\n}\n\n"
             + "fn twice(mut order: Order) {\n    mut order.add(1)\n    add_line(mut order, 10)\n}\n\n"
             + "fn finish(owned order: Order) -> Int {\n    twice(mut order)\n    add_line(mut order, 100)\n    return order.total\n}\n\n"
             + "fn main() {\n    var order = Order(total: 0, note: \"\")\n    twice(mut order)\n    print(\"{order.total} {finish(owned order)}\")\n}\n",
             "11 122\n"),
            (
                "param",
                WithMain("    var order = Order(total: 1, note: \"a\")\n    add_line(mut order, 5)\n    add_line(mut order, 10)\n    print(\"{order.total}\")"),
                "16\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    private static async Task Mut_calls_write_back_to_receivers_and_record_fields(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("nested",
             "record Customer {\n    name: Text\n}\n\nrecord Order {\n    customer: Customer\n\n    mut fn rename(name: Text) {\n        customer.name = name\n    }\n}\n\n"
             + "fn main() {\n    var order = Order(customer: Customer(name: \"ana\"))\n    mut order.rename(\"bo\")\n    print(\"{order}\")\n}\n",
             "Order(customer: Customer(name: \"bo\"))\n"),
            ("fieldarg",
             "record Inner {\n    count: Int\n}\n\nrecord Outer {\n    inner: Inner\n    label: Text\n}\n\n"
             + "fn bump(mut count: Int) {\n    count += 1\n}\n\nfn tag(mut inner: Inner) {\n    inner.count *= 10\n}\n\n"
             + "fn main() {\n    var outer = Outer(inner: Inner(count: 1), label: \"x\")\n    bump(mut outer.inner.count)\n    tag(mut outer.inner)\n    print(\"{outer}\")\n}\n",
             "Outer(inner: Inner(count: 20), label: \"x\")\n"),
            ("fieldrecv",
             "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n}\n\nrecord Pair {\n    left: Counter\n    right: Counter\n}\n\n"
             + "fn main() {\n    var pair = Pair(left: Counter(count: 0), right: Counter(count: 5))\n    mut pair.left.bump()\n    mut pair.left.bump()\n    mut pair.right.bump()\n    print(\"{pair}\")\n}\n",
             "Pair(left: Counter(count: 2), right: Counter(count: 6))\n"),
            ("selffield",
             "fn double(mut n: Int) {\n    n *= 2\n}\n\nrecord Box {\n    size: Int\n\n    mut fn grow() {\n        double(mut size)\n        size += 1\n    }\n}\n\n"
             + "fn main() {\n    var box = Box(size: 3)\n    mut box.grow()\n    print(\"{box.size}\")\n}\n",
             "7\n"),
            (
                "mutfn",
                WithMain("    var order = Order(total: 0, note: \"\")\n    mut order.add(3)\n    mut order.add(4)\n    print(\"{order.total}\")"),
                "7\n"),
            (
                "barebump",
                BareMutCallTests.MarkedCounter + "fn main() {\n    var c = Counter(count: 0)\n    mut c.bump()\n    mut c.many(5)\n    mut c.twice()\n    print(\"{c.count}\")\n    print(\"{c}\")\n}\n",
                "10\nCounter(count: 10)\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static Task Values_not_passed_with_mut_are_never_changed(CancellationToken cancellationToken) =>
        RunsAsync(
            "noshare",
            WithMain("    var order = Order(total: 1, note: \"a\")\n    let before = order\n    var other = order\n    add_line(mut order, 5)\n    other.total = 100\n    show(before)\n    show(order)\n    show(other)"),
            "1\n6\n100\n",
            cancellationToken);

    [Test]
    private static Task An_owned_parameter_can_be_changed_by_the_function_that_holds_it(CancellationToken cancellationToken) =>
        RunsAsync(
            "owned",
            Order + "fn finish(owned order: Order) -> Order {\n    order.note = \"done\"\n    mut order.add(1)\n    return order\n}\n\n"
            + "fn main() {\n    let order = Order(total: 1, note: \"\")\n    let done = finish(owned order)\n    print(\"{done}\")\n}\n",
            "Order(total: 2, note: \"done\")\n",
            cancellationToken);

    [Test]
    private static Task A_frozen_value_reads_like_the_value_it_came_from(CancellationToken cancellationToken) =>
        RunsAsync(
            "frozen",
            WithMain("    var order = Order(total: 3, note: \"a\")\n    add_line(mut order, 1)\n    let shared = frozen order\n    show(shared)\n    show(order)"),
            "4\n4\n",
            cancellationToken);

    private static async Task Mut_calls_follow_expression_and_control_flow_order(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] rows =
        [
            ("loop",
             WithMain("    var order = Order(total: 0, note: \"\")\n    for i in 1..5 {\n        add_line(mut order, i)\n        mut order.add(1)\n    }\n    print(\"{order.total}\")"),
             "14\n"),
            ("valued",
             "record Stock {\n    count: Int\n}\n\nfn take(mut count: Int) -> Int {\n    count -= 1\n    return count\n}\n\n"
             + "fn main() {\n    var stock = Stock(count: 3)\n    let left = take(mut stock.count) + take(mut stock.count)\n    print(\"{left} {stock.count}\")\n}\n",
             "3 1\n"),
            ("ifvalue",
             "record Stock {\n    count: Int\n    spare: Int\n}\n\nfn take(mut count: Int) -> Int {\n    count -= 1\n    return count\n}\n\n"
             + "fn main() {\n    var stock = Stock(count: 5, spare: 9)\n    var n = 0\n    for i in 0..3 {\n"
             + "        n += if i == 1 {\n            let left = take(mut stock.spare)\n            left * 100\n        } else {\n            take(mut stock.count)\n        }\n    }\n"
             + "    print(\"{n} {stock}\")\n}\n",
             "807 Stock(count: 3, spare: 8)\n"),
        ];

        foreach (var (name, program, output) in rows)
        {
            await RunsAsync(name, program, output, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static Task A_stop_inside_a_mut_function_reads_the_same_both_ways(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "ownstop",
            "fn bump(mut n: Int) {\n    n += 9223372036854775807\n}\n\nfn main() {\n    var n = 1\n    bump(mut n)\n    print(\"{n}\")\n}\n",
            string.Empty,
            70,
            "Agni stopped the program: whole-number overflow in 1 + 9223372036854775807 at ownstop.agni:2:7",
            cancellationToken);

    [Test]
    private static Task Mut_parameters_lower_to_references(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("dotnet signature", A_mut_parameter_is_a_by_reference_parameter_in_dotnet),
                ("core form", The_core_form_marks_mut_parameters_and_passes_a_reference),
            ], cancellationToken);

    private static async Task A_mut_parameter_is_a_by_reference_parameter_in_dotnet(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("ownbyref");
        Agni.Emit.ProgramFiles files = await kit.CompileOrFailAsync(
            "fn bump(mut n: Int, owned m: Int, k: Int) {\n    n += m + k\n}\n\nfn main() {\n    var n = 1\n    bump(mut n, owned 2, 3)\n    print(\"{n}\")\n}\n",
            "ownbyref.agni",
            cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new System.Runtime.Loader.AssemblyLoadContext("ownbyref", isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            MethodInfo bump = program.GetType("ownbyref")!.GetMethod("bump", BindingFlags.NonPublic | BindingFlags.Static)!;
            ParameterInfo[] parameters = bump.GetParameters();
            Check.True(parameters[0].ParameterType.IsByRef, "the mut parameter is passed by reference");
            Check.True(!parameters[1].ParameterType.IsByRef && !parameters[2].ParameterType.IsByRef, "the other parameters are passed by value");
            object?[] arguments = [10L, 20L, 30L];
            bump.Invoke(null, arguments);
            Check.Equal(60L, arguments[0], "the caller's value changed in place");
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task The_core_form_marks_mut_parameters_and_passes_a_reference(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower("fn bump(mut n: Int, owned m: Int) {\n    n += m\n}\n\nfn main() {\n    var n = 1\n    bump(mut n, owned 2)\n}\n");
        string printed = CorePrinter.Print(program);
        Check.Contains("fn bump(mut n: Int, owned m: Int) -> Nothing", printed);
        Check.Contains("do (call bump (ref n) 2)", printed);
        CoreFunction bump = program.FindFunction("bump")!;
        Check.Equal(CoreLocalKind.MutParameter, bump.Parameters[0].Kind, "mut parameter kind");
        Check.Equal(CoreLocalKind.OwnedParameter, bump.Parameters[1].Kind, "owned parameter kind");
    }
}
