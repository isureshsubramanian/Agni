using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;

namespace Agni.Tests.Collections;

internal static class CollectionsMoreTests
{
    [Test]
    private static Task Sets_print_their_items_in_first_seen_order(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("Set_print", WithMain("let s = Set([1, 2, 1])\nprint(\"{s}\")"), "Set([1, 2])\n"),
            ("Set_empty", WithMain("let xs: List<Int> = []\nlet s = Set(xs)\nprint(\"{s}\")"), "Set([])\n"),
            ("Set_nested", WithMain("let xs = [Set([2, 1])]\nprint(\"{xs}\")"), "[Set([2, 1])]\n"),
            ("Set_bool", WithMain("let s = Set([true, false, true])\nprint(\"{s}\")"), "Set([true, false])\n"),
            ("Set_text", WithMain("let s = Set([\"b\", \"a\", \"b\"])\nprint(\"{s}\")"), "Set([\"b\", \"a\"])\n"),
            ("Set_single", WithMain("let s = Set([9])\nprint(\"{s}\")"), "Set([9])\n"),
            ("Set_negative", WithMain("let s = Set([-1, 0])\nprint(\"{s}\")"), "Set([-1, 0])\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task Sets_and_maps_compare_by_contents(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("Set_equal", WithMain("print(\"{Set([1, 2]) == Set([2, 1])}\")"), "true\n"),
            ("Set_different", WithMain("print(\"{Set([1, 2]) == Set([1, 3])}\")"), "false\n"),
            ("Set_duplicates_equal", WithMain("print(\"{Set([1, 1]) == Set([1])}\")"), "true\n"),
            ("Set_unequal_size", WithMain("print(\"{Set([1]) == Set([1, 2])}\")"), "false\n"),
            ("Set_nested_equal", WithMain("print(\"{[Set([1, 2])] == [Set([2, 1])]}\")"), "true\n"),
            ("Map_equality_order", WithMain("print(\"{[2: 20, 1: 10] == [1: 10, 2: 20]}\")"), "true\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task Replacing_a_map_key_keeps_its_first_position(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("Map_order", WithMain("var m = [2: 20, 1: 10]\nmut m.set(2, 30)\nmut m.set(3, 40)\nprint(\"{m}\")"), "[2: 30, 1: 10, 3: 40]\n"),
            ("Map_duplicate", WithMain("let m = [2: 20, 1: 10, 2: 30]\nprint(\"{m}\")"), "[2: 30, 1: 10]\n"),
            ("maporder",
                WithMain("    var m = [\"b\": 1]\n    mut m.set(\"a\", 2)\n    mut m.set(\"b\", 3)\n    mut m.set(\"c\", 4)\n    print(\"{m}\")"),
                "[\"b\": 3, \"a\": 2, \"c\": 4]\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task List_items_infer_the_types_of_empty_lists_and_None(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("Nested_empty", WithMain("let xs = [[], [9]]\nprint(\"{xs}\")"), "[[], [9]]\n"),
            ("Empty_last", WithMain("let xs = [[9], []]\nprint(\"{xs}\")"), "[[9], []]\n"),
            ("Deep_empty", WithMain("let xs = [[[]], [[9]]]\nprint(\"{xs}\")"), "[[[]], [[9]]]\n"),
            ("Several_empty", WithMain("let xs = [[], [], [9], []]\nprint(\"{xs}\")"), "[[], [], [9], []]\n"),
            ("Text_empty", WithMain("let xs = [[], [\"a\"]]\nprint(\"{xs}\")"), "[[], [\"a\"]]\n"),
            ("Bool_empty", WithMain("let xs = [[], [true]]\nprint(\"{xs}\")"), "[[], [true]]\n"),
            ("None_first", WithMain("let xs = [None, Some(1)]\nprint(\"{xs}\")"), "[None, Some(1)]\n"),
            ("None_last", WithMain("let xs = [Some(1), None]\nprint(\"{xs}\")"), "[Some(1), None]\n"),
            ("Many_none", WithMain("let xs = [None, None, Some(1)]\nprint(\"{xs}\")"), "[None, None, Some(1)]\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }
}
