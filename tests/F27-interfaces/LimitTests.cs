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
