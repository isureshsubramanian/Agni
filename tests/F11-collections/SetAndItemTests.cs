using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class SetAndItemTests
{
    [Test(Smoke = true)]
    private static Task A_set_is_made_from_a_list_and_answers_contains_and_length(CancellationToken cancellationToken) =>
        RunsAsync(
            "sets",
            WithMain("    let s = Set([3, 1, 3, 2, 1])\n    print(\"{s.length} {s.contains(2)} {s.contains(5)}\")\n    let words: Set<Text> = Set([\"tea\", \"tea\"])\n    print(\"{words.length} {words.contains(\"tea\")}\")\n"
                + "    let none: List<Byte> = []\n    let empty = Set(none)\n    print(\"{empty.length}\")"),
            "3 true false\n1 true\n0\n",
            cancellationToken);

    [Test]
    private static Task A_loop_over_a_set_goes_through_each_item_once_in_first_seen_order(CancellationToken cancellationToken) =>
        RunsAsync(
            "setloop",
            WithMain("    for n in Set([3, 1, 3, 2, 1]) {\n        print(\"{n}\")\n    }"),
            "3\n1\n2\n",
            cancellationToken);

    [Test]
    private static Task A_set_does_not_change_when_its_list_changes_later(CancellationToken cancellationToken) =>
        RunsAsync(
            "setcopy",
            "fn has_all(s: Set<Int>, xs: List<Int>) -> Bool {\n    for x in xs {\n        if not s.contains(x) {\n            return false\n        }\n    }\n    return true\n}\n\n"
                + WithMain("    var xs = [1, 2]\n    let s = Set(xs)\n    mut xs.push(3)\n    print(\"{s.length} {s.contains(3)} {has_all(s, [2, 1])} {has_all(s, xs)}\")"),
            "2 false true false\n",
            cancellationToken);

    [Test]
    private static async Task Making_a_set_needs_one_list_of_simple_items(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let s = Set(1)", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let s = Set([1], [2])", DiagnosticCodes.WrongArgumentCount);
        BodyRejectedWith("    let s = Set([[1]])", DiagnosticCodes.NotYetSupported);
        Diagnostic other = BodyRejectedWith("    let s = Set([1])\n    let n = s.first()", DiagnosticCodes.UnknownName);
        Check.Contains(".contains", other.Message);
        BodyRejectedWith("    let s = Set([1])\n    let n = s[0]", DiagnosticCodes.OperatorNotForType);
    }

    [Test(Smoke = true)]
    private static Task Get_gives_an_option_and_never_stops(CancellationToken cancellationToken) =>
        RunsAsync(
            "listget",
            WithMain("    let xs = [10, 20]\n    print(\"{xs.get(0)} {xs.get(1)} {xs.get(2)} {xs.get(-1)}\")\n    match xs.get(1) {\n        Some(v) => print(\"got {v}\")\n        None => print(\"none\")\n    }\n    let words = [\"a\"]\n    print(\"{words.get(0)}\")"),
            "Some(10) Some(20) None None\ngot 20\nSome(\"a\")\n",
            cancellationToken);

    [Test]
    private static Task An_inner_list_taken_with_get_is_a_copy(CancellationToken cancellationToken) =>
        RunsAsync(
            "getcopy",
            WithMain("    let grid = [[1], [2]]\n    var inner = grid.get(0).unwrap()\n    mut inner.push(9)\n    print(\"{inner} {grid}\")"),
            "[1, 9] [[1], [2]]\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Set_replaces_one_item_and_leaves_copies_alone(CancellationToken cancellationToken) =>
        RunsAsync(
            "listset",
            WithMain("    var xs = [1, 2, 3]\n    let before = xs\n    mut xs.set(1, 20)\n    mut xs.set(2, 30)\n    print(\"{xs} {before}\")"),
            "[1, 20, 30] [1, 2, 3]\n",
            cancellationToken);

    [Test]
    private static Task Set_with_a_bad_index_stops_with_the_index_message(CancellationToken cancellationToken) =>
        StopsAsync(
            "listsetbad",
            WithMain("    var xs = [1, 2, 3]\n    mut xs.set(0, 5)\n    print(\"{xs}\")\n    mut xs.set(3, 9)"),
            "[5, 2, 3]\n",
            "Agni stopped the program: list index out of range in a list of 3 items with index 3 at f11listsetbad.agni:5:12",
            cancellationToken);

    [Test]
    private static async Task Get_and_set_check_their_arguments_and_set_needs_mut(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let xs = [1]\n    let v = xs.get(\"a\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    var xs = [1]\n    mut xs.set(0, \"a\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    var xs = [1]\n    xs.set(0, 2)", DiagnosticCodes.MutMissingAtCall);
        BodyRejectedWith("    let xs = [1]\n    mut xs.set(0, 2)", DiagnosticCodes.CannotChange);
        BodyRejectedWith("    let xs = [1]\n    let v: Int = xs.get(0)", DiagnosticCodes.AbsentValueNotHandled);
    }
}
