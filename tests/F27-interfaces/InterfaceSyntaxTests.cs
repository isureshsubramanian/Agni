using Agni.Diagnostics;
using Agni.Syntax;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Interfaces;

internal static class InterfaceSyntaxTests
{
    [Test]
    private static Task Interface_syntax_recovers_and_formats(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<SyntaxTree> Verify)[] rows =
        [
            ("public declaration and member views", "pub interface Shape {\n    mut fn resize(scale: Int) -> Int\n        requires scale > 0\n        ensures result > 0\n    fn reset()\n}\n",
                static tree =>
                {
                    Clean(tree);
                    InterfaceSyntax shape = new FileSyntax(tree.Root).Interfaces.Single();
                    Check.True(shape.IsPublic, "the interface is public");
                    Check.Equal("Shape", tree.TextOf(shape.Name));
                    InterfaceMemberSyntax[] members = [.. shape.Body.Members];
                    Check.SameItems(["resize", "reset"], members.Select(member => tree.TextOf(member.Name)));
                    Check.True(members[0].IsMutating, "resize is mutating");
                    Check.Equal("scale: Int", tree.TextOf(members[0].Parameters.Single().Node));
                    Check.Equal("Int", tree.TextOf(members[0].ReturnType!));
                    Check.SameItems([true, false], members[0].Promises.Select(promise => promise.IsRequires));
                    Check.True(members[1].ReturnType is null, "reset has no return type");
                }),
            ("provided list and trailing comma", "record Circle: Shape, Drawn,\n{\n    radius: Float\n}\n",
                static tree =>
                {
                    Clean(tree);
                    SyntaxNode record = tree.Root.ChildNodes().Single();
                    var provided = new ProvidedInterfacesSyntax(record.ChildNode(SyntaxKind.ProvidedInterfaces)!);
                    Check.SameItems(["Shape", "Drawn"], provided.Types.Select(tree.TextOf));
                    Check.Equal(2, provided.Node.ChildTokens().Count(token => token.Kind == TokenKind.Comma));
                }),
            ("generic limit", "fn size<T: Shape>(shape: T) -> Int {\n    return 0\n}\n",
                static tree =>
                {
                    Clean(tree);
                    var function = new FileSyntax(tree.Root).Functions.Single();
                    Check.Equal("Shape", tree.TextOf(function.GenericParameters!.ChildNode(SyntaxKind.GenericParameter)!.ChildNode(SyntaxKind.TypeReference)!));
                }),
            ("unclosed member body", "interface Shape {\n    fn area() {\n        return\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3511", "{")),
            ("async member", "interface Shape {\n    async fn area() -> Int\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3510", "async")),
            ("member body", "interface Shape {\n    fn area() -> Int\n    {\n        if true { return 1 }\n    }\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3511", "{")),
            ("field", "interface Shape {\n    radius: Float\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3510", "radius")),
            ("other declaration", "interface Shape {\n    record Hidden { n: Int }\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3510", "record")),
            ("missing closing brace before another declaration", "interface Shape {\n    fn area()\nfn main() {}\n",
                static tree =>
                {
                    Error(tree, "AGNI1103", "");
                    Check.Equal("main", tree.TextOf(new FileSyntax(tree.Root).Functions.Single().Name));
                }),
            ("missing closing brace at end of file", "interface Shape {\n    fn area()\n",
                static tree => Error(tree, "AGNI1103", "")),
            ("members on one line", "interface Shape { fn area() fn next() }\n",
                static tree => RecoverMember(tree, "AGNI1116", "fn", machineSafe: true)),
            ("generic interfaces are refused", "interface Shape<T> {\n    fn next()\n}\n",
                static tree => RecoverMember(tree, "AGNI3512", "<")),
            ("format, reparse and format again", "pub interface Shape{\nfn area( )->Float\n ensures result>=0.0\nfn perimeter()->Float\n ensures result>=0.0\nfn draw()\n}\nrecord Circle :Shape {radius : Float}\n",
                static tree =>
                {
                    Clean(tree);
                    string expected = "pub interface Shape {\n    fn area() -> Float\n        ensures result >= 0.0\n\n    fn perimeter() -> Float\n        ensures result >= 0.0\n    fn draw()\n}\n\nrecord Circle: Shape {\n    radius: Float\n}\n";
                    FormatResult formatted = Formatter.FormatText(tree.File.Text);
                    Check.True(formatted.IsFormatted, "the source formats successfully");
                    Check.Equal(expected, formatted.Text);
                    SyntaxTree reparsed = Parse(formatted.Text);
                    Clean(reparsed);
                    Check.Equal(formatted.Text, Formatter.FormatText(formatted.Text).Text);
                }),
            ("I1 through I5 round trip", ReadSamples(), static tree =>
                {
                    Clean(tree);
                    FormatResult formatted = Formatter.FormatText(tree.File.Text);
                    Check.True(formatted.IsFormatted, "the samples format successfully");
                    Clean(Parse(formatted.Text));
                    Check.Equal(formatted.Text, Formatter.FormatText(formatted.Text).Text);
                }),
        ];

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SyntaxTree tree = Parse(row.Source);
                Check.Equal(row.Source, tree.Rebuild());
                row.Verify(tree);
            }
            catch (CheckFailedException error)
            {
                throw new CheckFailedException($"{row.Label}: {error.Message}", error);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Interface_syntax_preserves_concrete_record_execution(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("concrete method call with interface syntax", static token => BehaviourKit.SameAsInterpreterAsync(
                    "interface_syntax",
                    "interface Shape {\n    fn area() -> Int\n}\n\nrecord Square: Shape {\n    side: Int\n\n    fn area() -> Int {\n        return side * side\n    }\n}\n\nfn main() {\n    let square = Square(side: 4)\n    print(\"{square.area()}\")\n}\n",
                    "16\n", 0, null, token)),
                ("concrete call with two interfaces", static token => BehaviourKit.SameAsInterpreterAsync(
                    "interface_provider",
                    "interface Shape { fn area() -> Float }\ninterface Labelled { fn label() -> Text }\n"
                    + "record Circle: Shape, Labelled {\nfn area() -> Float { return 2.0 }\nfn label() -> Text { return \"circle\" }\n}\n"
                    + "fn main() {\nlet circle = Circle\nprint(\"{circle.label()} {circle.area()}\")\n}\n",
                    "circle 2.0\n", 0, null, token)),
            ], cancellationToken);

    [Test]
    private static Task Structured_edit_anchors_after_an_interface(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SyntaxTree tree = Parse("interface Shape {\n    fn area()\n}\n");
        EditResult edit = StructuredEdit.Apply(tree,
            new EditInstruction(EditKind.InsertFunction, Text: "fn area() {}", After: "Shape"), static _ => null);
        Check.True(edit.Succeeded, edit.Problem?.Message ?? string.Empty);
        Check.Contains("after interface Shape", edit.Summary);
        SyntaxTree edited = Parse(edit.Text!);
        Clean(edited);
        Check.Equal("area", edited.TextOf(new FileSyntax(edited.Root).Functions.Single().Name));
        return Task.CompletedTask;
    }

    private static string ReadSamples() =>
        string.Join("\n", Enumerable.Range(1, 5).Select(number => InterfaceSamples.Read($"I{number}")));

    private static SyntaxTree Parse(string source) => Parser.Parse(new SourceFile("interface.agni", source));

    private static void Clean(SyntaxTree tree) => Check.Equal(0, tree.Diagnostics.Count, DiagnosticText.Format(tree.Diagnostics));

    private static void RecoverMember(SyntaxTree tree, string code, string underlined, bool machineSafe = false)
    {
        Error(tree, code, underlined, machineSafe);
        InterfaceMemberSyntax next = new FileSyntax(tree.Root).Interfaces.Single().Body.Members.Last();
        Check.Equal("next", tree.TextOf(next.Name));
    }

    private static void Error(SyntaxTree tree, string code, string underlined, bool machineSafe = false)
    {
        Check.Equal(1, tree.Diagnostics.Count, DiagnosticText.Format(tree.Diagnostics));
        Diagnostic diagnostic = tree.Diagnostics.Single();
        Check.Equal(code, diagnostic.Code, diagnostic.Message);
        Check.Equal(underlined, tree.File.Text.Substring(diagnostic.Location.Span.Start, diagnostic.Location.Span.Length));
        if (code != "AGNI1103")
        {
            Check.Equal(machineSafe, diagnostic.Fixes.Single().IsMachineSafe);
        }
    }
}
