using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Ownership.OwnershipKit;

namespace Agni.Tests.Ownership;

internal static class OwnershipCheckTests
{
    [Test(Smoke = true)]
    private static async Task The_sample_checks_without_errors(CancellationToken cancellationToken) =>
        Accepted(CheckText(await OwnershipSampleAsync("order", cancellationToken).ConfigureAwait(false)));

    [Test(Smoke = true)]
    private static async Task Using_a_value_after_handing_it_over_is_rejected_at_the_later_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic used = RejectedWith(WithMain("    let order = Order(total: 1, note: \"\")\n    archive(owned order)\n    show(order)"), DiagnosticCodes.UsedAfterHandedOver);
        Check.Equal("order", Underlined(used), "underlined");
        Check.Equal(29, used.Location.Start.Line, "the later line");
        Check.Contains("handed over with 'owned' on line 28", used.Message);
        Check.Equal("owned order", used.Location.File.Text.Substring(used.Related[0].Location.Span.Start, used.Related[0].Location.Span.Length), "related");
    }

    [Test]
    private static async Task Only_the_first_use_after_handing_over_is_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    archive(owned order)\n    show(order)\n    show(order)\n    print(\"{order.total}\")"));
        Only(file, DiagnosticCodes.UsedAfterHandedOver);
    }

    [Test]
    private static async Task Using_a_value_after_handing_it_over_in_the_same_call_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = Order + "fn keep(owned order: Order, total: Int) {\n}\n\nfn main() {\n    let order = Order(total: 1, note: \"\")\n    keep(owned order, order.total)\n}\n";
        Diagnostic used = RejectedWith(text, DiagnosticCodes.UsedAfterHandedOver);
        Check.Equal("order", Underlined(used), "underlined");
        Check.Equal(23, used.Location.Start.Column, "the second argument");
        Accepted(CheckText(Order + "fn keep(total: Int, owned order: Order) {\n}\n\nfn main() {\n    let order = Order(total: 1, note: \"\")\n    keep(order.total, owned order)\n}\n"));
    }

    [Test(Smoke = true)]
    private static async Task Handing_over_inside_a_loop_is_rejected_on_the_next_lap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic used = RejectedWith(WithMain("    let order = Order(total: 1, note: \"\")\n    for _ in 0..3 {\n        archive(owned order)\n    }"), DiagnosticCodes.UsedAfterHandedOver);
        Check.Equal(29, used.Location.Start.Line, "the hand-over line itself, reached again");
        Accepted(CheckText(WithMain("    for _ in 0..3 {\n        let order = Order(total: 1, note: \"\")\n        archive(owned order)\n    }")));
        Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    while true {\n        archive(owned order)\n        break\n    }")));
    }

    [Test]
    private static async Task A_hand_over_in_one_branch_counts_after_the_if(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n    }\n    show(order)"), DiagnosticCodes.UsedAfterHandedOver);
        Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n    } else {\n        show(order)\n    }")));
        Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n        return\n    }\n    show(order)")));
    }

    [Test]
    private static async Task A_hand_over_in_one_match_arm_counts_after_the_match(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string body = "    let order = Order(total: 1, note: \"\")\n    match order.total {\n        0 => archive(owned order)\n        else => show(order)\n    }\n";
        Accepted(CheckText(WithMain(body)));
        RejectedWith(WithMain(body + "    show(order)"), DiagnosticCodes.UsedAfterHandedOver);
    }

    [Test]
    private static async Task A_var_given_a_new_value_after_the_hand_over_can_be_used_again(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    archive(owned order)\n    order = Order(total: 2, note: \"\")\n    show(order)")));
        RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    archive(owned order)\n    order.total = 2"), DiagnosticCodes.UsedAfterHandedOver);
    }

    [Test(Smoke = true)]
    private static async Task Two_changes_to_one_value_in_one_call_are_rejected_at_the_later_one(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic twice = RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    merge(mut order, mut order)"), DiagnosticCodes.TwoChangesAtOnce);
        Check.Equal(26, twice.Location.Start.Column, "the second 'order'");
        Check.Equal(28, twice.Location.Start.Line, "line");
        Check.Equal(1, twice.Related.Count, "the first change is shown");
    }

    [Test]
    private static async Task A_value_and_its_own_field_overlap_but_two_fields_do_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Pair = "record Pair {\n    left: Int\n    right: Int\n}\n\nfn swap(mut a: Int, mut b: Int) {\n    let keep = a\n    a = b\n    b = keep\n}\n\nfn both(mut pair: Pair, mut n: Int) {\n}\n\n";
        Accepted(CheckText(Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    swap(mut pair.left, mut pair.right)\n}\n"));
        RejectedWith(Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    both(mut pair, mut pair.left)\n}\n", DiagnosticCodes.TwoChangesAtOnce);
        RejectedWith(Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    swap(mut pair.left, mut pair.left)\n}\n", DiagnosticCodes.TwoChangesAtOnce);
    }

    [Test]
    private static async Task A_mut_fn_and_a_mut_argument_on_the_same_value_overlap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "record Counter {\n    count: Int\n\n    mut fn take(mut other: Counter) {\n        count += other.count\n        other.count = 0\n    }\n}\n\n"
            + "fn main() {\n    var a = Counter(count: 1)\n    var b = Counter(count: 2)\n    mut a.take(mut b)\n    mut a.take(mut a)\n}\n";
        Diagnostic twice = RejectedWith(text, DiagnosticCodes.TwoChangesAtOnce);
        Check.Equal(14, twice.Location.Start.Line, "the second call");
    }

    [Test(Smoke = true)]
    private static async Task A_missing_mut_at_the_call_has_a_fix_that_adds_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    add_line(order, 5)"));
        Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
        Check.Equal("order", Underlined(missing), "underlined");
        Check.True(missing.Fixes[0].IsMachineSafe, "safe when the value is a var");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("add_line(mut order, 5)", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_missing_mut_in_front_of_a_mut_fn_call_has_a_fix_that_adds_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    order.add(5)"));
        Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
        Check.Equal("order.add(5)", Underlined(missing), "underlined");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("    mut order.add(5)", fixedText);
        Accepted(CheckText(fixedText));
        CheckedFile nested = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    print(\"{order.add(5)}\")"));
        Diagnostic inside = nested.AllDiagnostics.First(d => d.Code == DiagnosticCodes.MutMissingAtCall.Code);
        Check.Equal(0, inside.Fixes.Count, "no fix when the call is inside another expression");
    }

    [Test]
    private static async Task A_missing_owned_at_the_call_has_a_fix_that_adds_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    archive(order)"));
        Diagnostic missing = Only(file, DiagnosticCodes.OwnedMissingAtCall);
        Check.Equal("order", Underlined(missing), "underlined");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("archive(owned order)", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_marker_the_function_does_not_ask_for_is_removed_or_replaced(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile extra = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    show(mut order)"));
        Diagnostic notAsked = Only(extra, DiagnosticCodes.MarkerDoesNotMatch);
        Check.Equal("mut", Underlined(notAsked), "underlined");
        Check.Contains("    show(order)", ApplySafeFixes(extra));

        CheckedFile wrong = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    add_line(owned order, 1)"));
        Only(wrong, DiagnosticCodes.MarkerDoesNotMatch);
        Check.Contains("add_line(mut order, 1)", ApplySafeFixes(wrong));

        RejectedWith(WithMain("    var n = 1\n    print(mut \"{n}\")"), DiagnosticCodes.MarkerDoesNotMatch);
        RejectedWith(WithMain("    var n = 1\n    let order = Order(total: mut n, note: \"\")"), DiagnosticCodes.MarkerDoesNotMatch);
    }

    [Test]
    private static async Task Mut_in_front_of_a_call_that_changes_nothing_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "record Counter {\n    count: Int\n\n    fn twice() -> Int {\n        return count * 2\n    }\n\n    fn say() {\n        print(\"{count}\")\n    }\n}\n\n";
        CheckedFile file = CheckText(text + "fn main() {\n    var c = Counter(count: 1)\n    mut c.say()\n}\n");
        Diagnostic extra = Only(file, DiagnosticCodes.MarkerDoesNotMatch);
        Check.Equal("mut", Underlined(extra), "underlined");
        Accepted(CheckText(ApplySafeFixes(file)));
        RejectedWith(text + "fn hello() {\n}\n\nfn main() {\n    mut hello()\n}\n", DiagnosticCodes.MarkerDoesNotMatch);
    }

    [Test]
    private static async Task Mut_needs_a_value_the_caller_can_change(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    add_line(mut order, 1)"));
        Diagnostic frozenLet = Only(file, DiagnosticCodes.CannotChange);
        Check.Equal("order", Underlined(frozenLet), "underlined");
        Accepted(CheckText(ApplySafeFixes(file)));

        Diagnostic made = RejectedWith(WithMain("    add_line(mut Order(total: 1, note: \"\"), 1)"), DiagnosticCodes.NotAChangeablePlace);
        Check.Equal("Order(total: 1, note: \"\")", Underlined(made), "underlined");
        RejectedWith(Order + "fn f(order: Order) {\n    mut order.add(1)\n}\n", DiagnosticCodes.CannotChange);
        Accepted(CheckText(Order + "fn f(mut order: Order) {\n    mut order.add(1)\n    order.note = \"x\"\n    order = Order(total: 0, note: \"\")\n}\n"));
    }

    [Test(Smoke = true)]
    private static async Task Changing_a_value_after_frozen_is_rejected_at_the_later_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic changed = RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    let shared = frozen order\n    show(shared)\n    order.total = 2"), DiagnosticCodes.ChangedAfterFrozen);
        Check.Equal(30, changed.Location.Start.Line, "the later line");
        Check.Contains("'frozen' on line 28", changed.Message);
        RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    let shared = frozen order\n    add_line(mut order, 1)"), DiagnosticCodes.ChangedAfterFrozen);
        RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    let shared = frozen order\n    mut order.add(1)"), DiagnosticCodes.ChangedAfterFrozen);
        Accepted(CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    order.total = 2\n    let shared = frozen order\n    show(shared)\n    show(order)")));
    }

    [Test]
    private static async Task Mut_fn_belongs_inside_a_record(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("mut fn reset() {\n}\n\nfn main() {\n    reset()\n}\n");
        Diagnostic outside = Only(file, DiagnosticCodes.MutFunctionOutsideRecord);
        Check.Equal("mut", Underlined(outside), "underlined");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task Only_a_mut_fn_changes_its_records_fields(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n}\n");
        Accepted(file);
        Check.True(file.DataTypes[0].Members[0].Function.ChangesOwner, "the mut fn is recorded");
        RejectedWith("record Counter {\n    count: Int\n\n    fn bump() {\n        count += 1\n    }\n}\n", DiagnosticCodes.CannotChange);
        RejectedWith("record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += \"one\"\n    }\n}\n", DiagnosticCodes.OperatorNotForType);
    }

    [Test]
    private static async Task Parts_the_design_leaves_open_say_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("record Counter {\n    count: Int\n\n    mut fn take() -> Int {\n        count -= 1\n        return count\n    }\n}\n", DiagnosticCodes.NotYetSupported);
        RejectedWith(Order + "record Box {\n    order: Order\n}\n\nfn keep(owned order: Order) {\n}\n\nfn main() {\n    let box = Box(order: Order(total: 1, note: \"\"))\n    keep(owned box.order)\n}\n", DiagnosticCodes.NotYetSupported);
        RejectedWith(Order + "fn keep(owned order: Order) {\n}\n\nfn pass(mut order: Order) {\n    keep(owned order)\n}\n", DiagnosticCodes.NotYetSupported);
    }

    [Test]
    private static async Task Handing_over_a_value_that_is_not_a_name_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(WithMain("    archive(owned Order(total: 1, note: \"\"))")));
        CheckedFile file = CheckText(Order + "fn give(owned n: Int) {\n}\n\nfn main() {\n    let n = 1\n    give(owned n)\n    give(owned n + 1)\n}\n");
        Diagnostic used = Only(file, DiagnosticCodes.UsedAfterHandedOver);
        Check.Equal(16, used.Location.Start.Line, "line");
    }
}
