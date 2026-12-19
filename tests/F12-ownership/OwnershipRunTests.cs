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
    private static Task A_mut_parameter_changes_the_callers_variable(CancellationToken cancellationToken) =>
        RunsAsync(
            "param",
            WithMain("    var order = Order(total: 1, note: \"a\")\n    add_line(mut order, 5)\n    add_line(mut order, 10)\n    print(\"{order.total}\")"),
            "16\n",
            cancellationToken);

    [Test]
    private static Task Every_simple_type_can_be_changed_through_a_mut_parameter(CancellationToken cancellationToken) =>
        RunsAsync(
            "simple",
            "fn change(mut n: Int, mut x: Float, mut flag: Bool, mut word: Text, mut b: Byte) {\n    n += 1\n    x *= 2.0\n    flag = not flag\n    word = \"{word}!\"\n    b = 7\n}\n\n"
            + "fn main() {\n    var n = 1\n    var x = 1.5\n    var flag = false\n    var word = \"hi\"\n    var b: Byte = 1\n"
            + "    change(mut n, mut x, mut flag, mut word, mut b)\n    print(\"{n} {x} {flag} {word} {b}\")\n}\n",
            "2 3.0 true hi! 7\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_mut_fn_changes_the_record_it_is_called_on(CancellationToken cancellationToken) =>
        RunsAsync(
            "mutfn",
            WithMain("    var order = Order(total: 0, note: \"\")\n    mut order.add(3)\n    mut order.add(4)\n    print(\"{order.total}\")"),
            "7\n",
            cancellationToken);

    [Test]
    private static Task A_mut_fn_can_change_a_field_of_a_field(CancellationToken cancellationToken) =>
        RunsAsync(
            "nested",
            "record Customer {\n    name: Text\n}\n\nrecord Order {\n    customer: Customer\n\n    mut fn rename(name: Text) {\n        customer.name = name\n    }\n}\n\n"
            + "fn main() {\n    var order = Order(customer: Customer(name: \"ana\"))\n    mut order.rename(\"bo\")\n    print(\"{order}\")\n}\n",
            "Order(customer: Customer(name: \"bo\"))\n",
            cancellationToken);

    [Test]
    private static Task A_field_passed_with_mut_is_written_back_into_its_record(CancellationToken cancellationToken) =>
        RunsAsync(
            "fieldarg",
            "record Inner {\n    count: Int\n}\n\nrecord Outer {\n    inner: Inner\n    label: Text\n}\n\n"
            + "fn bump(mut count: Int) {\n    count += 1\n}\n\nfn tag(mut inner: Inner) {\n    inner.count *= 10\n}\n\n"
            + "fn main() {\n    var outer = Outer(inner: Inner(count: 1), label: \"x\")\n    bump(mut outer.inner.count)\n    tag(mut outer.inner)\n    print(\"{outer}\")\n}\n",
            "Outer(inner: Inner(count: 20), label: \"x\")\n",
            cancellationToken);

    [Test]
    private static Task A_mut_fn_called_on_a_field_changes_that_field_only(CancellationToken cancellationToken) =>
        RunsAsync(
            "fieldrecv",
            "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n}\n\nrecord Pair {\n    left: Counter\n    right: Counter\n}\n\n"
            + "fn main() {\n    var pair = Pair(left: Counter(count: 0), right: Counter(count: 5))\n    mut pair.left.bump()\n    mut pair.left.bump()\n    mut pair.right.bump()\n    print(\"{pair}\")\n}\n",
            "Pair(left: Counter(count: 2), right: Counter(count: 6))\n",
            cancellationToken);

    [Test]
    private static Task A_mut_parameter_can_be_passed_on_with_mut(CancellationToken cancellationToken) =>
        RunsAsync(
            "chain",
            "fn inner(mut n: Int) {\n    n += 1\n}\n\nfn outer(mut n: Int) {\n    inner(mut n)\n    inner(mut n)\n    n *= 10\n}\n\n"
            + "fn main() {\n    var n = 1\n    outer(mut n)\n    print(\"{n}\")\n}\n",
            "30\n",
            cancellationToken);

    [Test]
    private static Task A_mut_fn_can_pass_one_of_its_fields_on_with_mut(CancellationToken cancellationToken) =>
        RunsAsync(
            "selffield",
            "fn double(mut n: Int) {\n    n *= 2\n}\n\nrecord Box {\n    size: Int\n\n    mut fn grow() {\n        double(mut size)\n        size += 1\n    }\n}\n\n"
            + "fn main() {\n    var box = Box(size: 3)\n    mut box.grow()\n    print(\"{box.size}\")\n}\n",
            "7\n",
            cancellationToken);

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

    [Test]
    private static Task Changes_inside_a_loop_add_up(CancellationToken cancellationToken) =>
        RunsAsync(
            "loop",
            WithMain("    var order = Order(total: 0, note: \"\")\n    for i in 1..5 {\n        add_line(mut order, i)\n        mut order.add(1)\n    }\n    print(\"{order.total}\")"),
            "14\n",
            cancellationToken);

    [Test]
    private static Task A_call_that_changes_a_field_and_gives_a_value_runs_once_in_order(CancellationToken cancellationToken) =>
        RunsAsync(
            "valued",
            "record Stock {\n    count: Int\n}\n\nfn take(mut count: Int) -> Int {\n    count -= 1\n    return count\n}\n\n"
            + "fn main() {\n    var stock = Stock(count: 3)\n    let left = take(mut stock.count) + take(mut stock.count)\n    print(\"{left} {stock.count}\")\n}\n",
            "3 1\n",
            cancellationToken);

    [Test]
    private static Task Owned_and_mut_parameters_can_be_changed_again_with_mut(CancellationToken cancellationToken) =>
        RunsAsync(
            "passon",
            Order + "fn add_line(mut order: Order, cents: Int) {\n    order.total += cents\n}\n\n"
            + "fn twice(mut order: Order) {\n    mut order.add(1)\n    add_line(mut order, 10)\n}\n\n"
            + "fn finish(owned order: Order) -> Int {\n    twice(mut order)\n    add_line(mut order, 100)\n    return order.total\n}\n\n"
            + "fn main() {\n    var order = Order(total: 0, note: \"\")\n    twice(mut order)\n    print(\"{order.total} {finish(owned order)}\")\n}\n",
            "11 122\n",
            cancellationToken);

    [Test]
    private static Task A_change_inside_an_if_value_happens_only_on_the_branch_taken(CancellationToken cancellationToken) =>
        RunsAsync(
            "ifvalue",
            "record Stock {\n    count: Int\n    spare: Int\n}\n\nfn take(mut count: Int) -> Int {\n    count -= 1\n    return count\n}\n\n"
            + "fn main() {\n    var stock = Stock(count: 5, spare: 9)\n    var n = 0\n    for i in 0..3 {\n"
            + "        n += if i == 1 {\n            let left = take(mut stock.spare)\n            left * 100\n        } else {\n            take(mut stock.count)\n        }\n    }\n"
            + "    print(\"{n} {stock}\")\n}\n",
            "807 Stock(count: 3, spare: 8)\n",
            cancellationToken);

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

    [Test]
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
