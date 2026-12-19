using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;

namespace Agni.Tests.Collections;

internal static class CollectionsMoreTests
{
    [Test]
    private static Task Set_print(CancellationToken cancellationToken) =>
        RunsAsync("Set_print", WithMain("let s = Set([1, 2, 1])\nprint(\"{s}\")"), "Set([1, 2])\n", cancellationToken);

    [Test]
    private static Task Set_empty(CancellationToken cancellationToken) =>
        RunsAsync("Set_empty", WithMain("let xs: List<Int> = []\nlet s = Set(xs)\nprint(\"{s}\")"), "Set([])\n", cancellationToken);

    [Test]
    private static Task Set_nested(CancellationToken cancellationToken) =>
        RunsAsync("Set_nested", WithMain("let xs = [Set([2, 1])]\nprint(\"{xs}\")"), "[Set([2, 1])]\n", cancellationToken);

    [Test]
    private static Task Set_equal(CancellationToken cancellationToken) =>
        RunsAsync("Set_equal", WithMain("print(\"{Set([1, 2]) == Set([2, 1])}\")"), "true\n", cancellationToken);

    [Test]
    private static Task Set_different(CancellationToken cancellationToken) =>
        RunsAsync("Set_different", WithMain("print(\"{Set([1, 2]) == Set([1, 3])}\")"), "false\n", cancellationToken);

    [Test]
    private static Task Map_order(CancellationToken cancellationToken) =>
        RunsAsync("Map_order", WithMain("var m = [2: 20, 1: 10]\nmut m.set(2, 30)\nmut m.set(3, 40)\nprint(\"{m}\")"), "[2: 30, 1: 10, 3: 40]\n", cancellationToken);

    [Test]
    private static Task Map_copy(CancellationToken cancellationToken) =>
        RunsAsync("Map_copy", WithMain("var m = [2: 20]\nlet saved = m\nmut m.set(1, 10)\nprint(\"{saved} {m}\")"), "[2: 20] [2: 20, 1: 10]\n", cancellationToken);

    [Test]
    private static Task Nested_empty(CancellationToken cancellationToken) =>
        RunsAsync("Nested_empty", WithMain("let xs = [[], [9]]\nprint(\"{xs}\")"), "[[], [9]]\n", cancellationToken);

    [Test]
    private static Task None_first(CancellationToken cancellationToken) =>
        RunsAsync("None_first", WithMain("let xs = [None, Some(1)]\nprint(\"{xs}\")"), "[None, Some(1)]\n", cancellationToken);

    [Test]
    private static Task Empty_last(CancellationToken cancellationToken) =>
        RunsAsync("Empty_last", WithMain("let xs = [[9], []]\nprint(\"{xs}\")"), "[[9], []]\n", cancellationToken);

    [Test]
    private static Task Deep_empty(CancellationToken cancellationToken) =>
        RunsAsync("Deep_empty", WithMain("let xs = [[[]], [[9]]]\nprint(\"{xs}\")"), "[[[]], [[9]]]\n", cancellationToken);

    [Test]
    private static Task Several_empty(CancellationToken cancellationToken) =>
        RunsAsync("Several_empty", WithMain("let xs = [[], [], [9], []]\nprint(\"{xs}\")"), "[[], [], [9], []]\n", cancellationToken);

    [Test]
    private static Task Text_empty(CancellationToken cancellationToken) =>
        RunsAsync("Text_empty", WithMain("let xs = [[], [\"a\"]]\nprint(\"{xs}\")"), "[[], [\"a\"]]\n", cancellationToken);

    [Test]
    private static Task Bool_empty(CancellationToken cancellationToken) =>
        RunsAsync("Bool_empty", WithMain("let xs = [[], [true]]\nprint(\"{xs}\")"), "[[], [true]]\n", cancellationToken);

    [Test]
    private static Task None_last(CancellationToken cancellationToken) =>
        RunsAsync("None_last", WithMain("let xs = [Some(1), None]\nprint(\"{xs}\")"), "[Some(1), None]\n", cancellationToken);

    [Test]
    private static Task Many_none(CancellationToken cancellationToken) =>
        RunsAsync("Many_none", WithMain("let xs = [None, None, Some(1)]\nprint(\"{xs}\")"), "[None, None, Some(1)]\n", cancellationToken);

    [Test]
    private static Task Set_bool(CancellationToken cancellationToken) =>
        RunsAsync("Set_bool", WithMain("let s = Set([true, false, true])\nprint(\"{s}\")"), "Set([true, false])\n", cancellationToken);

    [Test]
    private static Task Set_text(CancellationToken cancellationToken) =>
        RunsAsync("Set_text", WithMain("let s = Set([\"b\", \"a\", \"b\"])\nprint(\"{s}\")"), "Set([\"b\", \"a\"])\n", cancellationToken);

    [Test]
    private static Task Set_single(CancellationToken cancellationToken) =>
        RunsAsync("Set_single", WithMain("let s = Set([9])\nprint(\"{s}\")"), "Set([9])\n", cancellationToken);

    [Test]
    private static Task Set_negative(CancellationToken cancellationToken) =>
        RunsAsync("Set_negative", WithMain("let s = Set([-1, 0])\nprint(\"{s}\")"), "Set([-1, 0])\n", cancellationToken);

    [Test]
    private static Task Set_duplicates_equal(CancellationToken cancellationToken) =>
        RunsAsync("Set_duplicates_equal", WithMain("print(\"{Set([1, 1]) == Set([1])}\")"), "true\n", cancellationToken);

    [Test]
    private static Task Set_unequal_size(CancellationToken cancellationToken) =>
        RunsAsync("Set_unequal_size", WithMain("print(\"{Set([1]) == Set([1, 2])}\")"), "false\n", cancellationToken);

    [Test]
    private static Task Set_nested_equal(CancellationToken cancellationToken) =>
        RunsAsync("Set_nested_equal", WithMain("print(\"{[Set([1, 2])] == [Set([2, 1])]}\")"), "true\n", cancellationToken);

    [Test]
    private static Task Map_duplicate(CancellationToken cancellationToken) =>
        RunsAsync("Map_duplicate", WithMain("let m = [2: 20, 1: 10, 2: 30]\nprint(\"{m}\")"), "[2: 30, 1: 10]\n", cancellationToken);

    [Test]
    private static Task Map_equality_order(CancellationToken cancellationToken) =>
        RunsAsync("Map_equality_order", WithMain("print(\"{[2: 20, 1: 10] == [1: 10, 2: 20]}\")"), "true\n", cancellationToken);

}
