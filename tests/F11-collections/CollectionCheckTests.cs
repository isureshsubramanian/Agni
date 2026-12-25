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
    private static async Task Collection_copy_notes_match_sharing_and_mutation(CancellationToken cancellationToken)
    {
        string orders = await CollectionsKit.SampleAsync("orders", cancellationToken).ConfigureAwait(false);
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("orders sample",
                orders,
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.True(!file.HasErrors, "no errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
                    Check.True(file.AllDiagnostics.All(d => d.Code == DiagnosticCodes.CollectionCopied.Code && d.Severity == Severity.Note), "only copy notes");
                }),
            ("mutation after sharing",
                "    var orders = [1, 2]\n    let saved = orders\n    mut orders.push(3)\n    print(\"{saved.length}\")",
                static source =>
                {
                    CheckedFile file = CheckBody(source);
                    Diagnostic note = Only(file, DiagnosticCodes.CollectionCopied);
                    Check.Equal(Severity.Note, note.Severity, "a note");
                    Check.True(!file.HasErrors, "a note is not an error");
                    Check.Equal("orders.push(3)", Underlined(note), "the changing line");
                    Check.Contains("The list 'orders' may be copied here, once", note.Message);
                    Check.Contains("shared on line 3", note.Message);
                    Diagnostic map = Only(CheckBody("    var m = [\"a\": 1]\n    let saved = m\n    mut m.set(\"a\", 2)"), DiagnosticCodes.CollectionCopied);
                    Check.Contains("The map 'm' may be copied here, once", map.Message);
                    Only(CheckBody("    var xs = [1]\n    var ys = xs\n    mut ys.push(2)"), DiagnosticCodes.CollectionCopied);
                    Only(CheckBody("    var xs: List<Int> = []\n    for i in 0..3 {\n        mut xs.push(i)\n        let copy = xs\n    }"), DiagnosticCodes.CollectionCopied);
                }),
            ("a list, set or map kept in a record gives no note",
                "record Basket {\n    seen: Set<Text>\n    items: List<Int>\n    prices: Map<Int, Int>\n\n    mut fn put(item: Int) {\n        mut items.push(item)\n    }\n}\n\nfn main() {\n    var b = Basket(seen: Set([\"a\"]), items: [], prices: [:])\n    let saved = b\n    mut b.seen.add(\"b\")\n    mut b.items.push(1)\n    mut b.prices.set(1, 2)\n    mut b.put(3)\n    print(\"{saved} {b}\")\n}\n",
                static source =>
                {
                    Check.Equal(string.Empty, DiagnosticText.Format(CheckText(source).AllDiagnostics), "no note and no error");
                }),
            ("a built-in property cannot be assigned",
                "    var xs = [3]\n    xs.length = 4",
                static source =>
                {
                    Diagnostic error = Only(CheckBody(source), DiagnosticCodes.CannotChange);
                    Check.Contains("cannot be assigned", error.Message);
                    Check.Contains("Use ", error.Message);
                }),
            ("mutation without sharing",
                "    var xs: List<Int> = []\n    for i in 0..3 {\n        mut xs.push(i)\n    }\n    print(\"{xs.length} {xs[0]} {xs.contains(1)}\")\n    let part = xs[0..1]\n    mut xs.push(9)",
                static source =>
                {
                    Accepted(CheckBody(source));
                    Accepted(CheckText("fn total(xs: List<Int>) -> Int {\n    return xs.length\n}\n\nfn main() {\n    var xs = [1]\n    let n = total(xs)\n    mut xs.push(n)\n}\n"));
                    Accepted(CheckText("fn fill(mut xs: List<Int>) {\n    mut xs.push(1)\n}\n\nfn main() {\n    var xs = [1]\n    fill(mut xs)\n    mut xs.push(2)\n    let ys = xs\n}\n"));
                    Accepted(CheckBody("    var xs = [1]\n    let ys = xs\n    xs = [2]\n    mut xs.push(3)"));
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
    private static async Task Collection_items_and_operations_enforce_element_types(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("list literal types",
                "    let xs: List<Int> = [1, \"two\", 3]",
                static source =>
                {
                    Diagnostic wrong = BodyRejectedWith(source, DiagnosticCodes.TypeMismatch);
                    Check.Equal("\"two\"", Underlined(wrong), "underlined");
                    Check.Contains("This list holds Int items", wrong.Message);
                    Diagnostic mixed = BodyRejectedWith("    let xs = [1.5, 2]", DiagnosticCodes.IntAndFloatMixed);
                    Check.Equal("2", Underlined(mixed), "the first item sets the item type");
                    Diagnostic nested = BodyRejectedWith("    let grid = [[1], [\"a\"]]", DiagnosticCodes.TypeMismatch);
                    Check.Equal("\"a\"", Underlined(nested), "nested");
                }),
            ("operation argument types",
                "    var names = [\"a\"]\n    mut names.push(3)",
                static source =>
                {
                    Diagnostic push = Only(CheckBody(source), DiagnosticCodes.TypeMismatch);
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
                }),
            ("byte literals",
                "    var bs: List<Byte> = [1, 2, 255]\n    mut bs.push(4)\n    let m: Map<Byte, Byte> = [1: 2]\n    print(\"{bs[0]} {m.get(1)}\")",
                static source =>
                {
                    Accepted(CheckBody(source));
                    Diagnostic big = BodyRejectedWith("    let bs: List<Byte> = [1, 256]", DiagnosticCodes.NumberDoesNotFitByte);
                    Check.Equal("256", Underlined(big), "out of range");
                }),
            ("mut and var required",
                "    var xs = [1]\n    xs.push(3)",
                static source =>
                {
                    CheckedFile file = CheckBody(source);
                    Diagnostic missing = Only(file, DiagnosticCodes.MutMissingAtCall);
                    Check.Contains("'.push()' changes 'xs' in place", missing.Message);
                    Accepted(CheckText(ApplySafeFixes(file)));
                    BodyRejectedWith("    let xs = [1]\n    mut xs.push(3)", DiagnosticCodes.CannotChange);
                    BodyRejectedWith("    var m = [\"a\": 1]\n    m.set(\"b\", 2)", DiagnosticCodes.MutMissingAtCall);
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
    private static async Task Collection_and_generic_types_require_valid_type_arguments(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("empty literal types",
                "    let names = []\n    print(\"{names.length}\")",
                static source =>
                {
                    Diagnostic list = BodyRejectedWith(source, DiagnosticCodes.CollectionTypeNotKnown);
                    Check.Equal("[]", Underlined(list), "list");
                    Diagnostic map = BodyRejectedWith("    var m = [:]", DiagnosticCodes.CollectionTypeNotKnown);
                    Check.Equal("[:]", Underlined(map), "map");
                    Accepted(CheckBody("    var names: List<Text> = []\n    var prices: Map<Text, Int> = [:]\n    mut names.push(\"a\")\n    mut prices.set(\"a\", 1)"));
                    Diagnostic swapped = BodyRejectedWith("    let m: Map<Text, Int> = []", DiagnosticCodes.TypeMismatch);
                    Check.Equal("[:]", ApplySafeFixes(CheckBody("    let m: Map<Text, Int> = []")).Split('=')[1].Trim().Split('\n')[0], "the fix writes an empty map");
                    Check.Contains("an empty map is written [:]", swapped.Message);
                }),
            ("range keys and items",
                "type Key = Int where value >= 1 and value <= 9\n\n",
                static source =>
                {
                    Accepted(CheckText(source + WithMain("    let m: Map<Key, Int> = [1: 2]\n    let s: Set<Key> = Set([1])\n    print(\"{m.get(1)} {s.contains(1)}\")")));
                    const string FloatRange = "type Fraction = Float where value >= 0.0 and value <= 1.0\n\n";
                    const string SupportedTypes = "range types based on those types";
                    Check.Contains(SupportedTypes, RejectedWith(FloatRange + "fn f(m: Map<Fraction, Int>) {}\n", DiagnosticCodes.NotYetSupported).Message);
                    Check.Contains(SupportedTypes, RejectedWith(FloatRange + "fn f(s: Set<Fraction>) {}\n", DiagnosticCodes.NotYetSupported).Message);
                    Check.Contains(SupportedTypes, RejectedWith(FloatRange + WithMain("    let key: Fraction = 0.5\n    let m = [key: 1]"), DiagnosticCodes.NotYetSupported).Message);
                }),
            ("range over a range",
                "type Key = Int where value >= 1 and value <= 9\n\ntype Tiny = Key where value <= 3\n\n",
                static source =>
                {
                    Accepted(CheckText(source + WithMain("    let m: Map<Tiny, Int> = [2: 1]\n    let s: Set<Tiny> = Set([2])")));
                    RejectedWith(source + WithMain("    var s: Set<Tiny> = Set([2])\n    mut s.add(0)"), DiagnosticCodes.WrittenValueBreaksRule);
                    RejectedWith(source + WithMain("    var m: Map<Tiny, Int> = [2: 1]\n    mut m.set(4, 1)"), DiagnosticCodes.WrittenValueBreaksRule);
                }),
            ("set insertion must fit its range",
                "type Key = Int where value >= 1 and value <= 9\n\n" + WithMain("    var s: Set<Key> = Set([1])\n    mut s.add(0)"),
                static source =>
                {
                    Diagnostic wrong = RejectedWith(source, DiagnosticCodes.WrittenValueBreaksRule);
                    Check.Equal("0", Underlined(wrong), "the item is outside Key");
                }),
            ("type argument arity",
                "    let m: Map<Text> = [:]",
                static source =>
                {
                    Diagnostic map = BodyRejectedWith(source, DiagnosticCodes.TypeArgumentsShape);
                    Check.Equal("Map<Text>", Underlined(map), "map");
                    BodyRejectedWith("    let xs: List<Int, Text> = [1]", DiagnosticCodes.TypeArgumentsShape);
                    BodyRejectedWith("    let n: Int<Text> = 1", DiagnosticCodes.TypeArgumentsShape);
                    RejectedWith("fn f<T>(x: T<Int>) {\n}\n", DiagnosticCodes.TypeArgumentsShape);
                    Diagnostic bare = RejectedWith("fn f(xs: List) {\n}\n", DiagnosticCodes.TypeArgumentsShape);
                    Check.Contains("here it has no types", bare.Message);
                }),
            ("type parameter names",
                "fn pair<T, T>(a: T) {\n}\n",
                static source =>
                {
                    RejectedWith(source, DiagnosticCodes.TypeDeclaredTwice);
                    RejectedWith("fn pair<Int>(a: Int) {\n}\n", DiagnosticCodes.TypeDeclaredTwice);
                    RejectedWith("record Point {\n    x: Int\n}\n\nfn pair<Point>(a: Point) {\n}\n", DiagnosticCodes.TypeDeclaredTwice);
                    Diagnostic style = RejectedWith("fn pair<t>(a: t) {\n}\n", DiagnosticCodes.NameStyle);
                    Check.Contains("write 'T'", style.Message);
                    RejectedWith("fn main<T>() {\n}\n", DiagnosticCodes.MainShape);
                }),
            ("missing inferred type",
                "fn make<T>() -> List<T> {\n    return []\n}\n\nfn main() {\n    let xs = make()\n}\n",
                static source =>
                {
                    Diagnostic unknown = RejectedWith(
                        source,
                        DiagnosticCodes.TypeParameterNotKnown);
                    Check.Equal("make", Underlined(unknown), "underlined");
                    Check.Contains("'T'", unknown.Message);
                    Accepted(CheckText("fn make<T>(item: T) -> List<T> {\n    return [item]\n}\n\nfn main() {\n    let xs = make(1)\n    let ys = make(xs)\n    print(\"{ys.length}\")\n}\n"));
                }),
            ("conflicting inferred types",
                "fn pick<T>(a: T, b: T) -> T {\n    return a\n}\n\nfn main() {\n    let x = pick(1, \"a\")\n}\n",
                static source =>
                {
                    Diagnostic wrong = RejectedWith(
                        source,
                        DiagnosticCodes.TypeMismatch);
                    Check.Equal("\"a\"", Underlined(wrong), "the second argument");
                    Check.Contains("Parameter 'b' of 'pick' is Int", wrong.Message);
                    RejectedWith("fn first<T>(xs: List<T>) -> T {\n    return xs[0]\n}\n\nfn main() {\n    let t: Text = first([1])\n}\n", DiagnosticCodes.TypeMismatch);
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
    private static async Task Generic_and_function_value_operations_obey_their_type_rules(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("generic operations",
                "fn same<T>(a: T, b: T) -> Bool {\n    return a == b\n}\n",
                static source =>
                {
                    Diagnostic same = RejectedWith(source, DiagnosticCodes.TypeParameterNeedsLimit);
                    Check.Equal("==", Underlined(same), "operator");
                    Accepted(CheckText("fn show<T>(a: T) {\n    print(\"{a}\")\n}\n"));
                    Accepted(CheckText("fn big<T: Ordered>(a: T) -> T {\n    return a\n}\n"));
                    RejectedWith("fn has<T>(xs: List<T>, x: T) -> Bool {\n    return xs.contains(x)\n}\n", DiagnosticCodes.NotYetSupported);
                    foreach (string genericEquality in new[]
                    {
                        "fn eq<T: Equal>(a: List<T>) -> Bool {\n    return a == a\n}\n",
                        "fn eq<T: Equal>(b: T?) -> Bool {\n    return b == None\n}\n",
                        "fn eq<T: Equal>(r: Result<T, Text>) -> Bool {\n    return r == r\n}\n",
                        "record W<T: Equal> {\n    x: T\n}\nfn eq<T: Equal>(b: W<T>) -> Bool {\n    return b == b\n}\n",
                        "fn has<T: Equal>(xs: List<T>, x: T) -> Bool {\n    return xs.contains(x)\n}\n",
                    })
                    {
                        Diagnostic honest = RejectedWith(genericEquality, DiagnosticCodes.NotYetSupported);
                        Check.Contains("contains a type parameter", honest.Message);
                        Check.True(!honest.Message.Contains("not decided yet", StringComparison.Ordinal), honest.Message);
                    }

                    Accepted(CheckBody("    let ys: List<Result<Nothing, Text>> = [Ok(), Err(\"a\")]\n    print(\"{same_items(ys, ys)}\")"));
                }),
            ("function value operations",
                "    let f = fn(x: Int) -> Int { x }\n    print(\"{f == f}\")",
                static source =>
                {
                    Diagnostic compare = BodyRejectedWith(source, DiagnosticCodes.NotYetSupported);
                    Check.Contains("whether two function values can be compared is not decided yet", compare.Message);
                    BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f}\")", DiagnosticCodes.NotYetSupported);
                    BodyRejectedWith("    let fs = [fn(x: Int) -> Int { x }]\n    print(\"{fs.contains(fs[0])}\")", DiagnosticCodes.NotYetSupported);
                    Accepted(CheckBody("    let grid = [[1]]\n    print(\"{grid.contains([1])} {grid == [[1]]} {grid}\")"));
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
}
