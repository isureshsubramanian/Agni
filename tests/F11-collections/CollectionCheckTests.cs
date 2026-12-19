using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class CollectionCheckTests
{
    [Test(Smoke = true)]
    private static async Task The_orders_sample_checks_with_only_copy_notes(CancellationToken cancellationToken)
    {
        CheckedFile file = CheckText(await CollectionsKit.SampleAsync("orders", cancellationToken).ConfigureAwait(false));
        Check.True(!file.HasErrors, "no errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        Check.True(file.AllDiagnostics.All(d => d.Code == DiagnosticCodes.CollectionCopied.Code && d.Severity == Severity.Note), "only copy notes");
    }

    [Test(Smoke = true)]
    private static async Task A_list_item_of_the_wrong_type_is_one_type_error_on_that_item(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic wrong = BodyRejectedWith("    let xs: List<Int> = [1, \"two\", 3]", DiagnosticCodes.TypeMismatch);
        Check.Equal("\"two\"", Underlined(wrong), "underlined");
        Check.Contains("This list holds Int items", wrong.Message);
        Diagnostic mixed = BodyRejectedWith("    let xs = [1.5, 2]", DiagnosticCodes.IntAndFloatMixed);
        Check.Equal("2", Underlined(mixed), "the first item sets the item type");
        Diagnostic nested = BodyRejectedWith("    let grid = [[1], [\"a\"]]", DiagnosticCodes.TypeMismatch);
        Check.Equal("\"a\"", Underlined(nested), "nested");
    }

    [Test]
    private static async Task Pushing_or_looking_up_an_item_of_the_wrong_type_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic push = Only(CheckBody("    var names = [\"a\"]\n    mut names.push(3)"), DiagnosticCodes.TypeMismatch);
        Check.Equal("3", Underlined(push), "push");
        Check.Contains("Parameter 'item' of 'push' is Text", push.Message);
        Diagnostic key = Only(CheckBody("    let m = [\"a\": 1]\n    let v = m.get(2)"), DiagnosticCodes.TypeMismatch);
        Check.Equal("2", Underlined(key), "key");
        Diagnostic value = Only(CheckBody("    var m = [\"a\": 1]\n    mut m.set(\"b\", \"c\")"), DiagnosticCodes.TypeMismatch);
        Check.Equal("\"c\"", Underlined(value), "value");
        Diagnostic entry = Only(CheckBody("    let m = [\"a\": 1, \"b\": true]"), DiagnosticCodes.TypeMismatch);
        Check.Equal("true", Underlined(entry), "entry");
        Diagnostic index = Only(CheckBody("    let xs = [1]\n    let v = xs[\"a\"]"), DiagnosticCodes.TypeMismatch);
        Check.Contains("A list index is an Int", index.Message);
    }

    [Test]
    private static async Task Written_numbers_become_bytes_inside_a_byte_list(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("    var bs: List<Byte> = [1, 2, 255]\n    mut bs.push(4)\n    let m: Map<Byte, Byte> = [1: 2]\n    print(\"{bs[0]} {m.get(1)}\")"));
        Diagnostic big = BodyRejectedWith("    let bs: List<Byte> = [1, 256]", DiagnosticCodes.NumberDoesNotFitByte);
        Check.Equal("256", Underlined(big), "out of range");
    }

    [Test(Smoke = true)]
    private static async Task An_empty_list_or_map_needs_its_type_written_down(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic list = BodyRejectedWith("    let names = []\n    print(\"{names.length}\")", DiagnosticCodes.CollectionTypeNotKnown);
        Check.Equal("[]", Underlined(list), "list");
        Diagnostic map = BodyRejectedWith("    var m = [:]", DiagnosticCodes.CollectionTypeNotKnown);
        Check.Equal("[:]", Underlined(map), "map");
        Accepted(CheckBody("    var names: List<Text> = []\n    var prices: Map<Text, Int> = [:]\n    mut names.push(\"a\")\n    mut prices.set(\"a\", 1)"));
        Diagnostic swapped = BodyRejectedWith("    let m: Map<Text, Int> = []", DiagnosticCodes.TypeMismatch);
        Check.Equal("[:]", ApplySafeFixes(CheckBody("    let m: Map<Text, Int> = []")).Split('=')[1].Trim().Split('\n')[0], "the fix writes an empty map");
        Check.Contains("an empty map is written [:]", swapped.Message);
    }

    [Test]
    private static async Task A_type_with_the_wrong_types_in_angle_brackets_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic map = BodyRejectedWith("    let m: Map<Text> = [:]", DiagnosticCodes.TypeArgumentsShape);
        Check.Equal("Map<Text>", Underlined(map), "map");
        BodyRejectedWith("    let xs: List<Int, Text> = [1]", DiagnosticCodes.TypeArgumentsShape);
        BodyRejectedWith("    let n: Int<Text> = 1", DiagnosticCodes.TypeArgumentsShape);
        RejectedWith("fn f<T>(x: T<Int>) {\n}\n", DiagnosticCodes.TypeArgumentsShape);
        Diagnostic bare = RejectedWith("fn f(xs: List) {\n}\n", DiagnosticCodes.TypeArgumentsShape);
        Check.Contains("here it has no types", bare.Message);
    }

    [Test(Smoke = true)]
    private static async Task A_type_parameter_that_no_argument_names_is_rejected_at_the_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic unknown = RejectedWith(
            "fn make<T>() -> List<T> {\n    return []\n}\n\nfn main() {\n    let xs = make()\n}\n",
            DiagnosticCodes.TypeParameterNotKnown);
        Check.Equal("make", Underlined(unknown), "underlined");
        Check.Contains("'T'", unknown.Message);
        Accepted(CheckText("fn make<T>(item: T) -> List<T> {\n    return [item]\n}\n\nfn main() {\n    let xs = make(1)\n    let ys = make(xs)\n    print(\"{ys.length}\")\n}\n"));
    }

    [Test]
    private static async Task Arguments_that_disagree_about_a_type_parameter_are_one_type_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic wrong = RejectedWith(
            "fn pick<T>(a: T, b: T) -> T {\n    return a\n}\n\nfn main() {\n    let x = pick(1, \"a\")\n}\n",
            DiagnosticCodes.TypeMismatch);
        Check.Equal("\"a\"", Underlined(wrong), "the second argument");
        Check.Contains("Parameter 'b' of 'pick' is Int", wrong.Message);
        RejectedWith("fn first<T>(xs: List<T>) -> T {\n    return xs[0]\n}\n\nfn main() {\n    let t: Text = first([1])\n}\n", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static async Task Type_parameters_are_named_once_with_a_capital_and_clash_with_nothing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith("fn pair<T, T>(a: T) {\n}\n", DiagnosticCodes.TypeDeclaredTwice);
        RejectedWith("fn pair<Int>(a: Int) {\n}\n", DiagnosticCodes.TypeDeclaredTwice);
        RejectedWith("record Point {\n    x: Int\n}\n\nfn pair<Point>(a: Point) {\n}\n", DiagnosticCodes.TypeDeclaredTwice);
        Diagnostic style = RejectedWith("fn pair<t>(a: t) {\n}\n", DiagnosticCodes.NameStyle);
        Check.Contains("write 'T'", style.Message);
        RejectedWith("fn main<T>() {\n}\n", DiagnosticCodes.MainShape);
    }

    [Test]
    private static async Task A_value_of_a_type_parameter_cannot_be_compared_or_printed_yet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic same = RejectedWith("fn same<T>(a: T, b: T) -> Bool {\n    return a == b\n}\n", DiagnosticCodes.NotYetSupported);
        Check.Equal("==", Underlined(same), "operator");
        RejectedWith("fn show<T>(a: T) {\n    print(\"{a}\")\n}\n", DiagnosticCodes.NotYetSupported);
        RejectedWith("fn big<T: Ordered>(a: T) -> T {\n    return a\n}\n", DiagnosticCodes.NotYetSupported);
        RejectedWith("fn has<T>(xs: List<T>, x: T) -> Bool {\n    return xs.contains(x)\n}\n", DiagnosticCodes.NotYetSupported);
    }

    [Test]
    private static async Task Printing_a_set_or_a_function_value_and_comparing_function_values_are_not_supported_yet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic set = BodyRejectedWith("    let s = Set([1])\n    print(\"{s}\")", DiagnosticCodes.NotYetSupported);
        Check.Contains("how a set prints is not decided yet", set.Message);
        RejectedWith("record Box {\n    items: Set<Int>\n}\n\nfn main() {\n    let b = Box(items: Set([1]))\n    print(\"{b}\")\n}\n", DiagnosticCodes.NotYetSupported);
        Diagnostic compare = BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f == f}\")", DiagnosticCodes.NotYetSupported);
        Check.Contains("whether two function values can be compared is not decided yet", compare.Message);
        BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f}\")", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let fs = [fn(x: Int) -> Int { x }]\n    print(\"{fs.contains(fs[0])}\")", DiagnosticCodes.NotYetSupported);
        Accepted(CheckBody("    let grid = [[1]]\n    print(\"{grid.contains([1])} {grid == [[1]]} {grid}\")"));
    }

    [Test]
    private static async Task Map_indexing_set_changes_and_other_map_keys_are_not_supported_yet(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let s: Set<Int> = [1]", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let m = [\"a\": 1]\n    let v = m[\"a\"]", DiagnosticCodes.NotYetSupported);
        Diagnostic push = BodyRejectedWith("    var s = Set([1])\n    mut s.push(2)", DiagnosticCodes.NotYetSupported);
        Check.Contains("changing a set is not decided yet", push.Message);
        BodyRejectedWith("    let s = Set([1.5])", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let m: Map<Float, Int> = [:]", DiagnosticCodes.NotYetSupported);
        BodyRejectedWith("    let m = [1.5: 1]", DiagnosticCodes.NotYetSupported);
    }

    [Test(Smoke = true)]
    private static async Task Changing_a_collection_needs_mut_and_a_var(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    var xs = [1]\n    xs.push(3)");
        Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
        Check.Contains("'.push()' changes 'xs' in place", missing.Message);
        Accepted(CheckText(ApplySafeFixes(file)));
        BodyRejectedWith("    let xs = [1]\n    mut xs.push(3)", DiagnosticCodes.CannotChange);
        BodyRejectedWith("    var m = [\"a\": 1]\n    m.set(\"b\", 2)", DiagnosticCodes.MutMissingAtCall);
    }

    [Test]
    private static async Task Reading_something_a_collection_does_not_have_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic brackets = BodyRejectedWith("    let xs = [1]\n    print(\"{xs.length()}\")", DiagnosticCodes.NotAFunction);
        Check.Equal("()", Underlined(brackets), "the brackets");
        Diagnostic field = BodyRejectedWith("    let xs = [1]\n    print(\"{xs.size}\")", DiagnosticCodes.UnknownField);
        Check.Contains("'.length'", field.Message);
        BodyRejectedWith("    let xs = [1]\n    let n = xs.count()", DiagnosticCodes.UnknownName);
        Diagnostic notList = BodyRejectedWith("    let n = 5\n    print(\"{n[0]}\")", DiagnosticCodes.OperatorNotForType);
        Check.Equal("[", Underlined(notList), "the bracket");
    }

    [Test]
    private static async Task The_core_form_names_type_parameters_and_the_types_each_call_fills_in(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn first<T>(xs: List<T>) -> T {\n    return xs[0]\n}\n\nfn main() {\n    var xs = [1]\n    mut xs.push(2)\n    print(\"{first(xs)} {first([\"a\"])}\")\n}\n");
        string core = CorePrinter.Print(CoreLowering.Lower(file));
        Check.Contains("fn first<T>", core);
        Check.Contains("(call first<Int>", core);
        Check.Contains("(call first<Text>", core);
        Check.Contains("ListPush", core);
    }

    [Test(Smoke = true)]
    private static async Task A_collection_changed_after_it_was_shared_gets_a_copy_note(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    var orders = [1, 2]\n    let saved = orders\n    mut orders.push(3)\n    print(\"{saved.length}\")");
        Diagnostic note = Only(file, DiagnosticCodes.CollectionCopied);
        Check.Equal(Severity.Note, note.Severity, "a note");
        Check.True(!file.HasErrors, "a note is not an error");
        Check.Equal("orders.push(3)", Underlined(note), "the changing line");
        Check.Contains("copies the list 'orders'", note.Message);
        Check.Contains("shared on line 3", note.Message);
        Diagnostic map = Only(CheckBody("    var m = [\"a\": 1]\n    let saved = m\n    mut m.set(\"a\", 2)"), DiagnosticCodes.CollectionCopied);
        Check.Contains("copies the map 'm'", map.Message);
        Only(CheckBody("    var xs = [1]\n    var ys = xs\n    mut ys.push(2)"), DiagnosticCodes.CollectionCopied);
        Only(CheckText("record Shop {\n    orders: List<Int>\n}\n\nfn main() {\n    var shop = Shop(orders: [])\n    mut shop.orders.push(1)\n}\n"), DiagnosticCodes.CollectionCopied);
        Only(CheckBody("    var xs: List<Int> = []\n    for i in 0..3 {\n        mut xs.push(i)\n        let copy = xs\n    }"), DiagnosticCodes.CollectionCopied);
    }

    [Test(Smoke = true)]
    private static async Task A_collection_that_is_not_shared_gets_no_note(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("    var xs: List<Int> = []\n    for i in 0..3 {\n        mut xs.push(i)\n    }\n    print(\"{xs.length} {xs[0]} {xs.contains(1)}\")\n    let part = xs[0..1]\n    mut xs.push(9)"));
        Accepted(CheckText("fn total(xs: List<Int>) -> Int {\n    return xs.length\n}\n\nfn main() {\n    var xs = [1]\n    let n = total(xs)\n    mut xs.push(n)\n}\n"));
        Accepted(CheckText("fn fill(mut xs: List<Int>) {\n    mut xs.push(1)\n}\n\nfn main() {\n    var xs = [1]\n    fill(mut xs)\n    mut xs.push(2)\n    let ys = xs\n}\n"));
        Accepted(CheckBody("    var xs = [1]\n    let ys = xs\n    xs = [2]\n    mut xs.push(3)"));
    }
}
