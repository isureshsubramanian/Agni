using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Interfaces;

internal static class InterfaceCheckTests
{
    private const string Shape = "interface Shape { fn area() -> Float }\n";
    private const string Circle = "record Circle: Shape { fn area() -> Float { return 2.0 } }\n";
    private const string Growable = "interface Growable { mut fn grow() }\n";

    [Test]
    private static Task Conformance_errors(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                Reject("missing member", Shape + InterfaceSamples.Read("R1"), DiagnosticCodes.InterfaceMemberMissing, "Blob", "fn area() -> Float"),
                Reject("result type", Shape + InterfaceSamples.Read("R2"),
                    DiagnosticCodes.InterfaceSignatureMismatch, "area", "Float instead of Int"),
                Reject("parameter name", "interface Shape { fn grow(amount: Int) }\nrecord Blob: Shape { fn grow(size: Int) {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "amount: Int"),
                Reject("parameter type", "interface Shape { fn grow(amount: Int) }\nrecord Blob: Shape { fn grow(amount: Byte) {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "amount: Int"),
                Reject("parameter count", "interface Shape { fn grow(amount: Int) }\nrecord Blob: Shape { fn grow() {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "take 1 parameter"),
                Reject("owned parameter", "interface Shape { fn grow(owned amount: List<Int>) }\nrecord Blob: Shape { fn grow(amount: List<Int>) {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "owned amount: List<Int>"),
                Reject("mut parameter", "interface Shape { fn grow(mut amount: List<Int>) }\nrecord Blob: Shape { fn grow(owned amount: List<Int>) {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "mut amount: List<Int>"),
                Reject("mut member", Growable + "record Blob: Growable { fn grow() {} }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "grow", "must be 'mut fn'"),
                Reject("unexpected mut on a value-returning member", Shape + "record Blob: Shape { mut fn area() -> Float { return 1.0 } }",
                    DiagnosticCodes.InterfaceSignatureMismatch, "area", "without 'mut'"),
                ("implementation requirement and safe fix", CheckRequiresFix),
                Reject("built-in limit", InterfaceSamples.Read("R4"), DiagnosticCodes.ProvidedTypeIsNotInterface, "Ordered", "only interfaces"),
                Reject("built-in type", InterfaceSamples.Read("R7"), DiagnosticCodes.ProvidedTypeIsNotInterface, "Int", "only interfaces"),
                Reject("repeat", "interface Shape {}\nrecord Blob: Shape, Shape {}", DiagnosticCodes.InterfaceProvidedTwice, "Shape", "already lists"),
                Reject("public interface takes a function", "pub interface Shape {\n    " + IntentLine + "    fn grow(f: fn() -> Int)\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "fn() -> Int", "A function value cannot appear in a public interface's parameter"),
                Reject("public interface gives a sequence", "pub interface Shape {\n    " + IntentLine + "    fn all() -> Seq<Int>\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "Seq<Int>", "A sequence (Seq) cannot appear in a public interface's result"),
                Reject("public function gives a list of functions", IntentLine + "pub fn makers() -> List<fn() -> Int> {\n    return []\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "List<fn() -> Int>", "public function's result"),
                Reject("public function takes a sequence", IntentLine + "pub fn total(xs: Seq<Int>) -> Int {\n    return 0\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "Seq<Int>", "public function's parameter"),
                Reject("public record holds a function", IntentLine + "pub record Job {\n    run: fn() -> Int\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "fn() -> Int", "public record's field"),
                Reject("public choice case holds a sequence", IntentLine + "pub choice Feed {\n    Lines(items: Seq<Int>)\n    Empty\n}",
                    DiagnosticCodes.CrossingFunctionOrSequence, "Seq<Int>", "public choice's case"),
            ], cancellationToken);

    [Test]
    private static Task Interface_values(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                Accept("widening, result and member call", Shape + Circle
                    + "fn make() -> Shape { return Circle }\nfn area_of(x: Shape) -> Float { return x.area() }\nfn main() { print(\"{area_of(make())}\") }"),
                Accept("mixed list and field", Shape + Circle
                    + "record Square: Shape { fn area() -> Float { return 4.0 } }\nrecord Group { shapes: List<Shape> }\n"
                    + "fn make() -> Group { return Group(shapes: [Circle, Square]) }\n"
                    + "fn first(g: Group) -> Float { return g.shapes[0].area() }"),
                Accept("mut call", Growable
                    + "record Blob: Growable { mut fn grow() {} }\nfn main() {\nvar b: Growable = Blob\nmut b.grow()\n}"),
                Reject("mut call needs a marker", Growable + "fn change(mut b: Growable) { b.grow() }",
                    DiagnosticCodes.MutMissingAtCall, "b.grow()", "mut b.grow()"),
                Reject("mut call needs a changeable value", Growable + "fn change(b: Growable) { mut b.grow() }",
                    DiagnosticCodes.CannotChange, "b", "cannot"),
                Accept("printing with interpolation", Shape + "fn show(s: Shape) { print(\"{s}\") }"),
                Accept("generic record providing a fixed interface", Shape
                    + "record Box<T>: Shape {\nitem: T\nfn area() -> Float { return 1.0 }\n}\n"
                    + "fn make() -> Shape { return Box(item: 1) }"),
                Reject("concrete type required", Shape + Circle + "fn narrow(s: Shape) -> Circle { return s }",
                    DiagnosticCodes.TypeMismatch, "s", "this is Shape"),
                Reject("generic mut argument requires an interface slot", Shape + Circle
                    + "fn change<T>(mut item: Shape, tag: T) {}\nfn main() {\nvar circle = Circle\nchange(mut circle, 1)\n}",
                    DiagnosticCodes.TypeMismatch, "circle", "must already be Shape"),
                Reject("unrelated value", Shape + InterfaceSamples.Read("R8"),
                    DiagnosticCodes.TypeMismatch, "3", "this is Int"),
                Reject("equality", Shape + "fn same(a: Shape, b: Shape) -> Bool { return a == b }",
                    DiagnosticCodes.OperatorNotForType, "==", "T: Equal"),
                Reject("missing method", Shape + "fn read(x: Shape) -> Float { return x.volume() }",
                    DiagnosticCodes.UnknownName, "volume", "interface 'Shape'"),
            ], cancellationToken);

    [Test]
    private static Task Interface_errors_stay_local(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                Reject("unknown interface member type", "interface Shape { fn area() -> Missing }\n" + Circle
                    + "fn read(x: Shape) -> Float { return x.area() }", DiagnosticCodes.UnknownType, "Missing", "no type named"),
                Reject("unknown implementation type", Shape + "record Blob: Shape { fn area() -> Missing { return 0 } }",
                    DiagnosticCodes.UnknownType, "Missing", "no type named"),
                Reject("no widening error after a missing member", Shape + "record Blob: Shape {}\nfn make() -> Shape { return Blob }",
                    DiagnosticCodes.InterfaceMemberMissing, "Blob", "has no area"),
                Reject("bare member in promise", "interface Shape {\nfn area() -> Float\nensures area() >= 0.0\n}\n" + Circle,
                    DiagnosticCodes.UnknownName, "area", "area"),
                Reject("side effect inside header", "fn noisy() -> Bool {\nprint(\"called\")\nreturn true\n}\n"
                    + "interface Shape {\nfn area() -> Float\nensures noisy()\n}\n", DiagnosticCodes.PromiseHasSideEffect, "noisy", "side effects"),
                Reject("lowercase interface name", "interface shape {}",
                    DiagnosticCodes.NameStyle, "shape", "capital letter"),
            ], cancellationToken);

    private static Task CheckRequiresFix(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckedFile file = CheckText(Shape + InterfaceSamples.Read("R3"));
        Diagnostic diagnostic = Only(file, DiagnosticCodes.InterfaceImplementationRequires);
        Check.Equal("requires", Underlined(diagnostic), "requires location");
        Check.Equal("        requires side >= 1.0\n", Slice(diagnostic.Fixes.Single().Edits.Single().Location), "whole line removed");
        Accepted(CheckText(ApplySafeFixes(file)));
        CheckedFile invalidRequirement = CheckText(Shape + """
            record Circle: Shape {
                fn area() -> Float
                    ensures result >= 0.0
                    requires undefined
                {
                    return 2.0
                }
            }
            """);
        Only(invalidRequirement, DiagnosticCodes.InterfaceImplementationRequires);
        Accepted(CheckText(ApplySafeFixes(invalidRequirement)));
        return Task.CompletedTask;
    }

    private static string Slice(SourceLocation location) =>
        location.File.Text.Substring(location.Span.Start, location.Span.Length);

    [Test]
    private static Task Requirements_and_guarantees_carry_interface_provenance(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckedFile file = CheckText("""
            interface Shape {
                fn area(scale: Float) -> Float
                    requires scale >= 0.0
                    ensures result >= old(scale) and nonnegative(result)
            }
            fn nonnegative(number: Float) -> Bool { return number >= 0.0 }
            record Circle: Shape {
                fn area(scale: Float) -> Float
                    ensures result == scale
                {
                    return scale
                }
            }
            fn read(s: Shape) -> Float { return s.area(scale: 2.0) }
            """);
        Accepted(file);
        InterfaceSymbol iface = file.Interfaces.Single();
        Check.Equal(TypeKind.Interface, iface.Type.Kind, "interface type");
        ProvidedMember match = file.DataTypes.Single().Conformances.Single().Members.Single();
        Check.True(match.Interface == iface && match.Member == iface.Members.Single(), "interface member identity");
        Check.True(file.SymbolOf(FirstOf(file, SyntaxKind.CallExpression)) is FunctionSymbol, "pure promise call bound");
        SyntaxNode call = file.Tree.Root.DescendantNodesAndSelf().Last(n => n.Kind == SyntaxKind.CallExpression);
        Check.True(file.SymbolOf(call) == match.Member, "interface call binds to header");
        IReadOnlyList<InheritedPromise> promises = match.Implementation.Function.InheritedPromises;
        Check.Equal(2, promises.Count, "inherited promise count");
        Check.True(promises.All(p => p.Interface == iface && p.Member == match.Member), "promise provenance");
        Check.True(new PromiseSyntax(promises[0].Line).IsRequires, "inherited requirement");
        Check.True(!new PromiseSyntax(promises[1].Line).IsRequires, "inherited guarantee");
        return Task.CompletedTask;
    }

    private static (string, Func<CancellationToken, Task>) Accept(string label, string source) =>
        (label, cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Accepted(CheckText(source));
            return Task.CompletedTask;
        });

    private static (string, Func<CancellationToken, Task>) Reject(string label, string source, DiagnosticCodeInfo code, string at, string message) =>
        (label, cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic diagnostic = RejectedWith(source, code);
            Check.Equal(at, Underlined(diagnostic), label);
            Check.Contains(message, diagnostic.Message);
            Check.True(code.Code is not ("AGNI3500" or "AGNI3501" or "AGNI3503" or "AGNI3504")
                || diagnostic.Fixes.Count > 0, "conformance diagnostic has a suggested fix");
            return Task.CompletedTask;
        });
}
