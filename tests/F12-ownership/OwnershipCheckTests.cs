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
    private static Task Uses_after_handing_over_report_the_first_invalid_use(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("restrictions after handover", Handing_over_a_value_limits_later_uses),
                ("first use only", Only_the_first_use_after_handing_over_is_reported),
                ("loops inside loops", Loops_inside_loops_are_walked_in_step_with_their_depth),
            ], cancellationToken);

    private static async Task Loops_inside_loops_are_walked_in_step_with_their_depth(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const int Depth = 14;
        string open = string.Concat(Enumerable.Repeat("while order.total > 0 {\n", Depth));
        string close = string.Concat(Enumerable.Repeat("}\n", Depth));
        CheckedFile quiet = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n" + open + "order.total = 0\n" + close));
        Accepted(quiet);
        Check.True(quiet.OwnershipLaps <= 4 * Depth, $"{Depth} loops inside each other took {quiet.OwnershipLaps} laps");
        CheckedFile moved = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n" + open + "archive(owned order)\n" + close));
        Check.Equal(1, moved.Diagnostics.Count(static d => d.Code == DiagnosticCodes.UsedAfterHandedOver.Code), "one report for the first use after the handover");
        Check.True(moved.OwnershipLaps <= 8 * Depth, $"{Depth} loops with a handover inside took {moved.OwnershipLaps} laps");
    }

    private static async Task Handing_over_a_value_limits_later_uses(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("use on a later line",
                WithMain("    let order = Order(total: 1, note: \"\")\n    archive(owned order)\n    show(order)"),
                static source =>
                {
                    Diagnostic used = RejectedWith(source, DiagnosticCodes.UsedAfterHandedOver);
                    Check.Equal("order", Underlined(used), "underlined");
                    Check.Equal(29, used.Location.Start.Line, "the later line");
                    Check.Contains("handed over with 'owned' on line 28", used.Message);
                    Check.Equal("owned order", used.Location.File.Text.Substring(used.Related[0].Location.Span.Start, used.Related[0].Location.Span.Length), "related");
                }),
            ("second argument uses handed-over value",
                Order + "fn keep(owned order: Order, total: Int) {\n}\n\nfn main() {\n    let order = Order(total: 1, note: \"\")\n    keep(owned order, order.total)\n}\n",
                static source =>
                {
                    Diagnostic used = RejectedWith(source, DiagnosticCodes.UsedAfterHandedOver);
                    Check.Equal("order", Underlined(used), "underlined");
                    Check.Equal(23, used.Location.Start.Column, "the second argument");
                    Accepted(CheckText(Order + "fn keep(total: Int, owned order: Order) {\n}\n\nfn main() {\n    let order = Order(total: 1, note: \"\")\n    keep(order.total, owned order)\n}\n"));
                }),
            ("whole value reassignment",
                WithMain("    var order = Order(total: 1, note: \"\")\n    archive(owned order)\n    order = Order(total: 2, note: \"\")\n    show(order)"),
                static source =>
                {
                    Accepted(CheckText(source));
                    RejectedWith(WithMain("    var order = Order(total: 1, note: \"\")\n    archive(owned order)\n    order.total = 2"), DiagnosticCodes.UsedAfterHandedOver);
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    private static async Task Only_the_first_use_after_handing_over_is_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    archive(owned order)\n    show(order)\n    show(order)\n    print(\"{order.total}\")"));
        Only(file, DiagnosticCodes.UsedAfterHandedOver);
    }

    [Test(Smoke = true)]
    private static async Task Handing_over_a_value_follows_control_flow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string body = "    let order = Order(total: 1, note: \"\")\n    match order.total {\n        0 => archive(owned order)\n        else => show(order)\n    }\n";
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("loop back edge",
                WithMain("    let order = Order(total: 1, note: \"\")\n    for _ in 0..3 {\n        archive(owned order)\n    }"),
                static source =>
                {
                    Diagnostic used = RejectedWith(source, DiagnosticCodes.UsedAfterHandedOver);
                    Check.Equal(29, used.Location.Start.Line, "the hand-over line itself, reached again");
                    Accepted(CheckText(WithMain("    for _ in 0..3 {\n        let order = Order(total: 1, note: \"\")\n        archive(owned order)\n    }")));
                    Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    while true {\n        archive(owned order)\n        break\n    }")));
                }),
            ("if branch",
                WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n    }\n    show(order)"),
                static source =>
                {
                    RejectedWith(source, DiagnosticCodes.UsedAfterHandedOver);
                    Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n    } else {\n        show(order)\n    }")));
                    Accepted(CheckText(WithMain("    let order = Order(total: 1, note: \"\")\n    if order.total > 0 {\n        archive(owned order)\n        return\n    }\n    show(order)")));
                }),
            ("match arm",
                WithMain(body),
                static source =>
                {
                    Accepted(CheckText(source));
                    RejectedWith(WithMain(body + "    show(order)"), DiagnosticCodes.UsedAfterHandedOver);
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Mut_arguments_and_receivers_cannot_overlap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Pair = "record Pair {\n    left: Int\n    right: Int\n}\n\nfn swap(mut a: Int, mut b: Int) {\n    let keep = a\n    a = b\n    b = keep\n}\n\nfn both(mut pair: Pair, mut n: Int) {\n}\n\n";
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("same argument twice",
                WithMain("    var order = Order(total: 1, note: \"\")\n    merge(mut order, mut order)"),
                static source =>
                {
                    Diagnostic twice = RejectedWith(source, DiagnosticCodes.TwoChangesAtOnce);
                    Check.Equal(26, twice.Location.Start.Column, "the second 'order'");
                    Check.Equal(28, twice.Location.Start.Line, "line");
                    Check.Equal(1, twice.Related.Count, "the first change is shown");
                }),
            ("record and field overlap",
                Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    swap(mut pair.left, mut pair.right)\n}\n",
                static source =>
                {
                    Accepted(CheckText(source));
                    RejectedWith(Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    both(mut pair, mut pair.left)\n}\n", DiagnosticCodes.TwoChangesAtOnce);
                    RejectedWith(Pair + "fn main() {\n    var pair = Pair(left: 1, right: 2)\n    swap(mut pair.left, mut pair.left)\n}\n", DiagnosticCodes.TwoChangesAtOnce);
                }),
            ("receiver and argument overlap",
                "record Counter {\n    count: Int\n\n    mut fn take(mut other: Counter) {\n        count += other.count\n        other.count = 0\n    }\n}\n\n"
                + "fn main() {\n    var a = Counter(count: 1)\n    var b = Counter(count: 2)\n    mut a.take(mut b)\n    mut a.take(mut a)\n}\n",
                static source =>
                {
                    Diagnostic twice = RejectedWith(source, DiagnosticCodes.TwoChangesAtOnce);
                    Check.Equal(14, twice.Location.Start.Line, "the second call");
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Ownership_markers_have_safe_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("missing markers", Missing_ownership_markers_have_safe_fixes),
                ("unrequested markers", A_marker_the_function_does_not_ask_for_is_removed_or_replaced),
            ], cancellationToken);

    private static async Task Missing_ownership_markers_have_safe_fixes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("mut argument fix",
                WithMain("    var order = Order(total: 1, note: \"\")\n    add_line(order, 5)"),
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
                    Check.Equal("order", Underlined(missing), "underlined");
                    Check.True(missing.Fixes[0].IsMachineSafe, "safe when the value is a var");
                    string fixedText = ApplySafeFixes(file);
                    Check.Contains("add_line(mut order, 5)", fixedText);
                    Accepted(CheckText(fixedText));
                }),
            ("mut receiver fix",
                WithMain("    var order = Order(total: 1, note: \"\")\n    order.add(5)"),
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
                    Check.Equal("order.add(5)", Underlined(missing), "underlined");
                    string fixedText = ApplySafeFixes(file);
                    Check.Contains("    mut order.add(5)", fixedText);
                    Accepted(CheckText(fixedText));
                    CheckedFile nested = CheckText(WithMain("    var order = Order(total: 1, note: \"\")\n    print(\"{order.add(5)}\")"));
                    Diagnostic inside = nested.AllDiagnostics.First(d => d.Code == DiagnosticCodes.MutMissingAtCall.Code);
                    Check.Equal(0, inside.Fixes.Count, "no fix when the call is inside another expression");
                }),
            ("owned argument fix",
                WithMain("    let order = Order(total: 1, note: \"\")\n    archive(order)"),
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Diagnostic missing = Only(file, DiagnosticCodes.OwnedMissingAtCall);
                    Check.Equal("order", Underlined(missing), "underlined");
                    string fixedText = ApplySafeFixes(file);
                    Check.Contains("archive(owned order)", fixedText);
                    Accepted(CheckText(fixedText));
                }),
            ("owned field advice",
                Order + "record Box {\n    order: Order\n}\n\nfn keep(owned order: Order) {\n}\n\n"
                + "fn pass(box: Box) {\n    keep(box.order)\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("var handover = box.order", missing.Message);
                    Check.Contains("owned handover", missing.Message);
                    Check.True(missing.Fixes.All(fix => !fix.IsMachineSafe), "copying a field requires review");
                    Diagnostic wrong = Only(CheckText(source.Replace("keep(box.order)", "keep(mut box.order)", StringComparison.Ordinal)),
                        DiagnosticCodes.MarkerDoesNotMatch);
                    Check.Contains("var handover = box.order", wrong.Message);
                    Diagnostic explicitField = Only(CheckText(source.Replace("keep(box.order)", "keep(owned box.order)", StringComparison.Ordinal)),
                        DiagnosticCodes.NotYetSupported);
                    Check.Contains("var handover = box.order", explicitField.Message);
                    Accepted(CheckText(source.Replace("    keep(box.order)", "    var handover = box.order\n    keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned field in a record function",
                "fn keep(owned n: Int) {\n}\n\nrecord Box {\n    seen: Int\n\n    fn pass() {\n        keep(seen)\n    }\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("var handover = seen", missing.Message);
                    Accepted(CheckText(source.Replace("        keep(seen)", "        var handover = seen\n        keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned nested field",
                "record Inner {\n    seen: Int\n}\n\nrecord Box {\n    inner: Inner\n}\n\n"
                + "fn keep(owned n: Int) {\n}\n\nfn pass(b: Box) {\n    keep((b.inner.seen))\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("var handover = (b.inner.seen)", missing.Message);
                    Accepted(CheckText(source.Replace("    keep((b.inner.seen))", "    var handover = (b.inner.seen)\n    keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned parameter",
                "fn keep(owned n: Int) {\n}\n\nfn pass(n: Int) {\n    keep(n)\n}\n\nfn forward(owned n: Int) {\n    keep(n)\n}\n",
                static source =>
                {
                    foreach (string header in new[] { "fn pass(n: Int)", "fn forward(owned n: Int)" })
                    {
                        string program = source[..source.IndexOf("fn pass", StringComparison.Ordinal)] + header + " {\n    keep(n)\n}\n";
                        CheckedFile file = CheckText(program);
                        Only(file, DiagnosticCodes.OwnedMissingAtCall);
                        Accepted(CheckText(ApplySafeFixes(file)));
                    }
                }),
            ("owned mut parameter",
                "fn keep(owned n: Int) {\n}\n\nfn pass(mut n: Int) {\n    let handover = n\n    keep(n)\n    n += handover\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("var handover_2 = n", missing.Message);
                    Accepted(CheckText(source.Replace("    keep(n)", "    var handover_2 = n\n    keep(owned handover_2)", StringComparison.Ordinal)));
                }),
            ("owned var still used",
                "fn keep(owned n: Int) {\n}\n\nfn main() {\n    var n = 1\n    keep(n)\n    print(\"{n}\")\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.True(!missing.Fixes.Single().IsMachineSafe, "adding owned would invalidate the later use");
                    Check.Contains("var handover = n", missing.Message);
                    Accepted(CheckText(source.Replace("    keep(n)", "    var handover = n\n    keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned list element and call result",
                "fn keep(owned n: Int) {\n}\n\nfn first() -> Int {\n    return 1\n}\n\n"
                + "fn main() {\n    let xs = [1]\n    keep(xs[0])\n}\n",
                static source =>
                {
                    foreach (string value in new[] { "xs[0]", "first()" })
                    {
                        CheckedFile file = CheckText(source.Replace("keep(xs[0])", $"keep({value})", StringComparison.Ordinal));
                        Diagnostic missing = Only(file, DiagnosticCodes.OwnedMissingAtCall);
                        Check.Contains($"owned {value}", missing.Message);
                        Accepted(CheckText(ApplySafeFixes(file)));
                    }
                }),
            ("owned map lookup",
                "fn keep(owned n: Int?) {\n}\n\nfn main() {\n    let counts: Map<Text, Int> = [\"a\": 1]\n    keep(counts.get(\"a\"))\n}\n",
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Diagnostic missing = Only(file, DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("owned counts.get", missing.Message);
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            ("owned field inside a visit",
                "keeper Box {\n    var seen: Int\n    invariant seen >= 0\n}\n\nfn keep(owned n: Int) {\n}\n\n"
                + "fn pass(b: Box) {\n    with b {\n        keep(b.seen)\n    }\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("inside the visit", missing.Message);
                    Check.Contains("var handover = b.seen", missing.Message);
                    Accepted(CheckText(source.Replace("        keep(b.seen)", "        var handover = b.seen\n        keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned field inside a parallel item",
                "record Box {\n    seen: Int\n}\n\nfn keep(owned n: Int) {\n}\n\nfn other() {\n}\n\n"
                + "async fn pass(b: Box) {\n    await parallel { keep(b.seen), other() }\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.Contains("before 'parallel'", missing.Message);
                    Check.Contains("var handover = b.seen", missing.Message);
                    Accepted(CheckText(source.Replace("    await parallel { keep(b.seen)", "    var handover = b.seen\n    await parallel { keep(owned handover)", StringComparison.Ordinal)));
                }),
            ("owned parallel value still used by another item",
                "fn keep(owned n: Int) {\n}\n\nfn show(n: Int) {\n}\n\n"
                + "async fn pass(n: Int) {\n    await parallel { keep(n), show(n) }\n}\n",
                static source =>
                {
                    Diagnostic missing = Only(CheckText(source), DiagnosticCodes.OwnedMissingAtCall);
                    Check.True(!missing.Fixes.Single().IsMachineSafe, "adding owned would invalidate the other item");
                    Check.Contains("var handover = n", missing.Message);
                    Accepted(CheckText(source.Replace("    await parallel { keep(n)", "    var handover = n\n    await parallel { keep(owned handover)", StringComparison.Ordinal)));
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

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
    private static Task Mut_requires_a_writable_value_and_a_changing_call(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("non-changing calls", Mut_in_front_of_a_call_that_changes_nothing_is_rejected),
                ("non-writable values", Mut_needs_a_value_the_caller_can_change),
            ], cancellationToken);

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
    private static Task Mut_functions_respect_record_boundaries(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("declaration placement", Mut_fn_belongs_inside_a_record),
                ("field changes", Only_a_mut_fn_changes_its_records_fields),
            ], cancellationToken);

    private static async Task Mut_fn_belongs_inside_a_record(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("mut fn reset() {\n}\n\nfn main() {\n    reset()\n}\n");
        Diagnostic outside = Only(file, DiagnosticCodes.MutFunctionOutsideRecord);
        Check.Equal("mut", Underlined(outside), "underlined");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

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
