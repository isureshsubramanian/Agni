using System.Reflection;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class PromiseSharingTests
{
    private const string LateDueDays =
        "fn late_due_days(due_days: List<Int>, today: Int) -> List<Int>\n"
        + "    ensures forall d in result: d < today\n"
        + "{\n"
        + "    var late: List<Int> = []\n"
        + "    var i = 0\n"
        + "    while i < due_days.length\n"
        + "        invariant forall d in late: d < today\n"
        + "        invariant 0 <= i and i <= due_days.length\n"
        + "        decreases due_days.length - i\n"
        + "    {\n"
        + "        if due_days[i] < today {\n"
        + "            mut late.push(due_days[i])\n"
        + "        }\n"
        + "        i = i + 1\n"
        + "    }\n"
        + "    return late\n"
        + "}\n\n";

    private static int CopyNotes(CheckedFile file) =>
        file.Diagnostics.Count(d => string.Equals(d.Code, DiagnosticCodes.CollectionCopied.Code, StringComparison.Ordinal));

    [Test(Smoke = true)]
    private static async Task Only_real_sharing_produces_copy_notes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("invariant reference",
                LateDueDays + "fn main() {\n    print(\"{late_due_days([5, 1, 9, 2], 4).length}\")\n}\n",
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.True(!file.HasErrors, "the example is accepted");
                    Check.Equal(0, CopyNotes(file), "no copy note comes from the invariant");
                }),
            ("assert and contract references",
                "    var xs: List<Int> = [1]\n    assert forall x in xs: x > 0\n    assert xs.length == 1\n    mut xs.push(2)",
                static source =>
                {
                    CheckedFile asserted = CheckBody(source);
                    Check.Equal(0, CopyNotes(asserted), "an assert does not share");
                    CheckedFile ensured = CheckText(
                        "fn grow(mut xs: List<Int>)\n    requires xs.length < 100\n    ensures xs.length == old(xs.length) + 1\n{\n    mut xs.push(1)\n}\n\n"
                        + "fn main() {\n    var xs: List<Int> = []\n    grow(mut xs)\n    mut xs.push(2)\n}\n");
                    Check.Equal(0, CopyNotes(ensured), "requires, ensures and old do not share");
                }),
            ("sharing by assignment",
                "fn f(today: Int) -> Int {\n    var late: List<Int> = []\n    var i = 0\n    while i < 3\n"
                + "        invariant forall d in late: d < today\n        decreases 3 - i\n    {\n"
                + "        let saved = late\n        mut late.push(today - 1)\n        i = i + 1\n    }\n    return late.length\n}\n",
                static source =>
                {
                    Diagnostic note = Only(CheckText(source), DiagnosticCodes.CollectionCopied);
                    Check.Contains("The list 'late' may be copied here, once", note.Message);
                    Check.Contains("shared on line 8", note.Message);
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

    [Test]
    private static Task The_example_runs_the_same_both_ways(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "promshare",
            LateDueDays + "fn main() {\n    let late = late_due_days([5, 1, 9, 2, 3], 4)\n    print(\"{late.length} {late[0]} {late[1]} {late[2]}\")\n}\n",
            "3 1 2 3\n",
            0,
            null,
            cancellationToken);

    [Test]
    private static Task Promises_observe_the_correct_value_without_copying(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("invariant", An_invariant_still_sees_the_changed_list_when_checked),
                ("old value", An_ensures_with_old_keeps_the_value_from_the_start),
                ("compiled list", The_compiled_list_is_not_copied_because_of_a_promise),
            ], cancellationToken);

    private static Task An_invariant_still_sees_the_changed_list_when_checked(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "promsees",
            "fn f() -> Int {\n    var xs: List<Int> = []\n    var i = 0\n    while i < 3\n        invariant xs.length <= 1\n        decreases 3 - i\n    {\n"
            + "        mut xs.push(i)\n        i = i + 1\n    }\n    return xs.length\n}\n\nfn main() {\n    print(\"{f()}\")\n}\n",
            string.Empty,
            70,
            "Agni stopped the program: a loop in f broke its promise invariant xs.length <= 1 at promsees.agni:5:9",
            cancellationToken);

    private static Task An_ensures_with_old_keeps_the_value_from_the_start(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "promold",
            "fn grow(mut xs: List<Int>)\n    ensures xs.length == old(xs).length + 1\n    ensures forall x in old(xs): x < 10\n{\n    mut xs.push(1)\n}\n\n"
            + "fn main() {\n    var xs = [4, 5]\n    grow(mut xs)\n    grow(mut xs)\n    print(\"{xs.length} {xs[2]} {xs[3]}\")\n}\n",
            "4 1 1\n",
            0,
            null,
            cancellationToken);

    private static async Task The_compiled_list_is_not_copied_because_of_a_promise(CancellationToken cancellationToken)
    {
        AgniList<long> days = new AgniList<long>(0).Add(5).Add(1).Add(2);
        object? result = await BehaviourKit.CallCompiledAsync(
            "promnocopy",
            LateDueDays + "fn main() {\n    print(\"{late_due_days([1], 4).length}\")\n}\n",
            "late_due_days",
            [days, 4L],
            cancellationToken).ConfigureAwait(false);
        Check.True(result is not null, "the function returns a list");
        PropertyInfo shared = result!.GetType().GetProperty("IsShared") ?? throw new CheckFailedException("the list has no IsShared");
        PropertyInfo length = result.GetType().GetProperty("Length") ?? throw new CheckFailedException("the list has no Length");
        Check.Equal(2L, length.GetValue(result), "two late days");
        Check.Equal(false, shared.GetValue(result), "the invariant and ensures did not mark the list shared, so no push copied it");
        Check.Equal(false, days.IsShared, "the input list was not marked shared by the loop's decreases line");
    }
}
