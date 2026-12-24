using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Interfaces;

internal static class LimitTests
{
    private const string Shape = """
        interface Shape {
            fn area() -> Float
        }
        record Square: Shape {
            side: Float
            fn area() -> Float { return side * side }
        }

        """;

    private const string Less = "fn less<T: Ordered>(a: T, b: T) -> Bool { return a < b }\n";

    [Test]
    private static Task Type_parameter_limits(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                Accept("record and interface arguments", Shape + """
                    fn area_of<T: Shape>(shape: T) -> Float { return shape.area() }
                    fn forward<U: Shape>(shape: U) -> Float { return area_of(shape) }
                    fn check(shape: Shape, square: Square) -> Float { return forward(shape) + forward(square) }
                    """),
                Accept("only the interface signature is needed", """
                    interface Shape {
                        fn area() -> Float
                    }
                    fn area_of<T: Shape>(shape: T) -> Float { return shape.area() }
                    """),
                Reject("forwarded printing checks the concrete type", """
                    keeper Stock { var count: Int }
                    fn show<T>(xs: List<T>) { print("{xs}") }
                    fn forward<U>(x: U) { show([x]) }
                    fn f(stock: Stock) { forward(stock) }
                    """, DiagnosticCodes.KeeperComparedOrPrinted, "forward"),
                Reject("generic record member checks the receiver's type arguments", """
                    keeper Stock { var count: Int }
                    record Box<T> {
                        item: T
                        fn show() -> Text { return "{item}" }
                    }
                    fn f(stock: Stock) { print(Box(item: stock).show()) }
                    """, DiagnosticCodes.KeeperComparedOrPrinted, "show"),
                Reject("provider checked at interface conversion", """
                    keeper K {
                        var n: Int
                    }
                    interface Show {
                        fn show() -> Text
                    }
                    record Box<T>: Show {
                        item: T
                        fn show() -> Text {
                            return "{item}"
                        }
                    }
                    fn go(s: Show) -> Text {
                        return s.show()
                    }
                    fn main() {
                        print(go(Box(item: K(n: 1))))
                    }
                    """, DiagnosticCodes.KeeperComparedOrPrinted, "Box(item: K(n: 1))"),
                Reject("provider checked at an interface limit", """
                    keeper K {
                        var n: Int
                    }
                    interface Show {
                        fn show() -> Text
                    }
                    record Box<T>: Show {
                        item: T
                        fn show() -> Text {
                            return "{item}"
                        }
                    }
                    fn go<T: Show>(s: T) -> Text {
                        return s.show()
                    }
                    fn main() {
                        print(go(Box(item: K(n: 1))))
                    }
                    """, DiagnosticCodes.KeeperComparedOrPrinted, "go"),
                Accept("generic conversion can hide an opaque part from printing", """
                    keeper K {
                        var n: Int
                    }
                    interface Show {
                        fn id() -> Int
                    }
                    record Box<T>: Show {
                        item: T
                        fn id() -> Int {
                            return 1
                        }
                    }
                    fn go<T>(x: T) -> Text {
                        let s: Show = Box(item: x)
                        return "{s}"
                    }
                    fn main() {
                        print(go(K(n: 1)))
                    }
                    """),
                Reject("repeated print sites produce one diagnostic", """
                    keeper K {
                        var n: Int
                    }
                    fn a<T>(x: T) -> Text {
                        let q = 1
                        return "{x} {x} {q}"
                    }
                    fn b<T, U>(x: T, y: U) -> Text {
                        return "{a(x)} {a(y)}"
                    }
                    fn main() {
                        print(b(1, K(n: 1)))
                    }
                    """, DiagnosticCodes.KeeperComparedOrPrinted, "b"),
                Reject("recursive forwarding keeps one diagnostic per argument",
                    "keeper Stock { var count: Int }\n"
                    + string.Concat(Enumerable.Range(0, 300).Select(i =>
                        $"fn step_{i}<T>(x: T) {{\n    print(\"{{x}}\")\n    step_{(i + 1) % 300}(x)\n}}\n"))
                    + "fn f(stock: Stock) { step_0(stock) }", DiagnosticCodes.KeeperComparedOrPrinted, "step_0"),
                Accept("storage and a safe conversion", """
                    keeper K {
                        var n: Int
                    }
                    interface Show {
                        fn show() -> Text
                    }
                    record Box<T>: Show {
                        item: T
                        fn show() -> Text {
                            return "{item}"
                        }
                    }
                    fn go(s: Show) -> Text {
                        return s.show()
                    }
                    fn main() {
                        let _ = Box(item: K(n: 1))
                        print(go(Box(item: 3)))
                    }
                    """),
                Accept("printing through an interface can show a record holding a keeper", """
                    interface View {
                        fn count() -> Int
                    }
                    keeper Stock { var size: Int }
                    record Box: View {
                        item: Stock
                        fn count() -> Int { return 1 }
                    }
                    fn f(box: View) { print("{box}") }
                    """),
                Accept("forwarded generic storage does not require printable values", """
                    keeper Stock { var count: Int }
                    fn store<T>(x: T) -> List<T> { return [x] }
                    fn forward<U>(x: U) -> List<U> { return store(x) }
                    fn f(stock: Stock) { let _ = forward(stock) }
                    """),
                Accept("printing an unrestricted parameter", """fn show<T>(x: T) { print("{x}") }"""),
                Accept("limit on a generic record", "record Box<T: Ordered> { item: T }\nfn box() -> Box<Int> { return Box(item: 3) }"),
                Reject("invalid limit", "fn f<T: Int>(x: T) -> Bool { return x == x }", DiagnosticCodes.InvalidTypeLimit, "Int"),
                Reject("missing interface member", Shape + "fn f<T: Shape>(x: T) -> T { return x.round() }", DiagnosticCodes.UnknownName, "round"),
                Reject("missing interface limit", Shape + "fn f<T>(x: T) -> Float { return x.area() }", DiagnosticCodes.TypeParameterNeedsLimit, "area"),
                Reject("record must declare conformance", Shape + """
                    record Other {
                        fn area() -> Float { return 0.0 }
                    }
                    fn area_of<T: Shape>(x: T) -> Float { return x.area() }
                    fn use_it(x: Other) -> Float { return area_of(x) }
                    """, DiagnosticCodes.TypeArgumentLacksLimit, "x"),
                Reject("ordered type argument", Less + "fn f(x: Bool) -> Bool { return less(x, x) }", DiagnosticCodes.TypeArgumentLacksLimit, "x"),
                Reject("cannot forward an unrestricted parameter", Less + "fn f<U>(x: U) -> Bool { return less(x, x) }", DiagnosticCodes.TypeArgumentLacksLimit, "x"),
                Reject("function argument to largest", InterfaceSamples.Read("I5") + InterfaceSamples.Read("R5"),
                    DiagnosticCodes.TypeArgumentLacksLimit, "[fn(x: Int) -> Int { x }]"),
                Reject("function value instantiation", Less + "fn f() -> fn(Bool, Bool) -> Bool { return less }", DiagnosticCodes.TypeArgumentLacksLimit, "less"),
                Reject("reserved limit name", "record Ordered { }", DiagnosticCodes.TypeDeclaredTwice, "Ordered"),
                Reject("record limit at construction", "record Box<T: Ordered> { item: T }\nfn f() { let _ = Box(item: true) }", DiagnosticCodes.TypeArgumentLacksLimit, "Box"),
                ("missing order has an applicable fix", token => CheckFix(InterfaceSamples.Read("R6"), "<", "Ordered", token)),
            ], cancellationToken);

    [Test]
    private static Task Ordered_and_equal_operations(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("comparison metadata", token =>
                {
                    token.ThrowIfCancellationRequested();
                    CheckedFile file = CheckText(
                        "fn f<T: Ordered>(a: T, b: T) -> Bool { return a < b or a <= b or a > b or a >= b or a == b or a != b }");
                    Accepted(file);
                    Check.Equal(6, file.GenericComparisons.Count);
                    Check.True(file.GenericComparisons.Values.All(type => type == file.Functions.Single().TypeParameters[0]), "operations use the declared type parameter");
                    return Task.CompletedTask;
                }),
                Accept("Int and Byte", Less + "fn f(b: Byte) -> Bool { return less(1, 2) and less(b, b) }"),
                Accept("Float including NaN", Less + "fn f() -> Bool { return less(0.0 / 0.0, 0.0) }"),
                Accept("Text through a limit", Less + """fn f() -> Bool { return less("𐀀", "") }"""),
                Accept("range item", "type Positive = Int where value > 0\n" + Less + "fn f(x: Positive) -> Bool { return less(x, x) }"),
                Accept("Equal on records and Ordered forwarding", """
                    record Item { number: Int }
                    fn equal<T: Equal>(a: T, b: T) -> Bool { return a == b and not (a != b) }
                    fn same<T: Ordered>(x: T) -> Bool { return equal(x, x) }
                    fn f(x: Item) -> Bool { return equal(x, x) }
                    """),
                ("list operations retain their item type", token =>
                {
                    token.ThrowIfCancellationRequested();
                    CheckedFile file = CheckText("""
                        fn f<T: Ordered>(xs: List<T>) -> List<T> {
                            let ys = sort(xs)
                            if is_sorted(ys) and same_items(xs, ys) { return ys }
                            return xs
                        }
                        """);
                    Accepted(file);
                    Check.Equal(3, file.TypeArguments.Count);
                    Check.True(file.TypeArguments.Values.All(types => types.Single() == file.Functions.Single().TypeParameters[0]), "operations use the declared type parameter");
                    return Task.CompletedTask;
                }),
                Reject("a keeper does not provide Equal", """
                    keeper Stock { var count: Int }
                    fn equal<T: Equal>(a: T) -> Bool { return a == a }
                    fn f(stock: Stock) -> Bool { return equal(stock) }
                    """, DiagnosticCodes.TypeArgumentLacksLimit, "stock"),
                Reject("a record holding a keeper does not provide Equal", """
                    keeper Stock { var count: Int }
                    record Box<T> { item: T }
                    fn equal<T: Equal>(a: T) -> Bool { return a == a }
                    fn f(box: Box<Stock>) -> Bool { return equal(box) }
                    """, DiagnosticCodes.TypeArgumentLacksLimit, "box"),
                Reject("Equal cannot order", "fn f<T: Equal>(a: T, b: T) -> Bool { return a < b }", DiagnosticCodes.TypeParameterNeedsLimit, "<"),
                Reject("function values do not provide Equal", "fn f<T: Equal>(x: T) -> Bool { return x == x }\nfn g(x: fn(Int) -> Int) -> Bool { return f(x) }", DiagnosticCodes.TypeArgumentLacksLimit, "x"),
                Reject("sequences do not provide Equal", "fn f<T: Equal>(x: T) -> Bool { return x == x }\nfn g(x: Seq<Int>) -> Bool { return f(x) }", DiagnosticCodes.TypeArgumentLacksLimit, "x"),
                Reject("sort needs Ordered items", "fn f(xs: List<Bool>) -> List<Bool> { return sort(xs) }", DiagnosticCodes.TypeArgumentLacksLimit, "xs"),
                Reject("Text order is only available through the limit", "fn f(a: Text, b: Text) -> Bool { return a < b }", DiagnosticCodes.OperatorNotForType, "<"),
                Reject("sort name is reserved", "fn sort() { }", DiagnosticCodes.FunctionDeclaredTwice, "sort"),
                Accept("sort keeps the range type", "type Positive = Int where value > 0\nfn f(xs: List<Positive>) -> List<Positive> { return sort(xs) }"),
            ], cancellationToken);

    [Test]
    private static Task Missing_equality_limit_has_an_applicable_fix(CancellationToken cancellationToken) =>
        CheckFix("fn f<T>(a: List<T>) -> Bool { return same_items(a, a) }", "a", "Equal", cancellationToken);

    private static (string, Func<CancellationToken, Task>) Accept(string label, string source) =>
        (label, token =>
        {
            token.ThrowIfCancellationRequested();
            Accepted(CheckText(source));
            return Task.CompletedTask;
        });

    private static (string, Func<CancellationToken, Task>) Reject(string label, string source, DiagnosticCodeInfo code, string at) =>
        (label, token =>
        {
            token.ThrowIfCancellationRequested();
            Check.Equal(at, Underlined(RejectedWith(source, code)), label);
            return Task.CompletedTask;
        });

    private static Task CheckFix(string source, string at, string limit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckedFile file = CheckText(source);
        Check.Equal(at, Underlined(Only(file, DiagnosticCodes.TypeParameterNeedsLimit)));
        string fixedSource = ApplySafeFixes(file);
        Check.Contains($"<T: {limit}>", fixedSource);
        Accepted(CheckText(fixedSource));
        return Task.CompletedTask;
    }
}
