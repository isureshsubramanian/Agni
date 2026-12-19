using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserStatementTests
{
    [Test]
    private static Task Statement_shapes_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, SyntaxTree> Read, Action<SyntaxTree> Verify)[] parsedSources =
        [
            (
                "Let with several names",
                "let (low, high) = bounds(values)",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    Check.SameItems(["low", "high"], new BindingSyntax(Statements(tree)[0]).Names.Select(tree.TextOf));
                }),
            (
                "Return with and without a value",
                "if done {\n    return\n}\nreturn n * 2",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    List<SyntaxNode> statements = Statements(tree);
                    SyntaxNode inner = new BlockSyntax(new IfSyntax((SyntaxNode)statements[0].Children[0]).Branches.First().Body).Statements.Single();
                    Check.Equal(1, inner.Children.Count);
                    Check.Equal(2, statements[1].Children.Count);
                }),
            (
                "While with break and continue",
                "while i < 10 {\n    i += 1\n    if i == 3 {\n        continue\n    }\n    break\n}",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    var loop = new WhileSyntax(Statements(tree)[0]);
                    Check.Equal("(i < 10)", Shape(tree, loop.Condition));
                    List<SyntaxNode> body = [.. new BlockSyntax(loop.Body).Statements];
                    Check.Equal(SyntaxKind.BreakStatement, body[2].Kind);
                }),
            (
                "For over a range",
                "for i in 1..21 {\n    print(fizz(i))\n}",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    var loop = new ForSyntax(Statements(tree)[0]);
                    Check.Equal("i", tree.TextOf(loop.Name));
                    Check.Equal("(1 .. 21)", Shape(tree, loop.Source));
                }),
            (
                "If else if else statement",
                "if n < 0 {\n    print(\"neg\")\n} else if n == 0 {\n    print(\"zero\")\n}\nelse {\n    print(\"pos\")\n}",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    var branch = new IfSyntax((SyntaxNode)Statements(tree)[0].Children[0]);
                    Check.Equal(2, branch.Branches.Count());
                    Check.True(branch.ElseBody is not null, "has else");
                }),
            (
                "Assert and mut call",
                "assert fizz(3) == \"Fizz\"\nmut prices.push(90)",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    List<SyntaxNode> statements = Statements(tree);
                    Check.Equal(SyntaxKind.AssertStatement, statements[0].Kind);
                    Check.Equal(SyntaxKind.MutCallStatement, statements[1].Kind);
                    Check.Equal(SyntaxKind.CallExpression, ((SyntaxNode)statements[1].Children[1]).Kind);
                }),
            (
                "Two statements on one line",
                "let a = 1 let b = 2",
                ParseBody,
                static tree =>
                {
                    Check.Equal("AGNI1110", Codes(tree));
                    Check.Equal(2, Statements(tree).Count);
                }),
            (
                "Generic close at line end ends the statement",
                "fn f(xs: List<Int>) -> List<Int> {\n    let ys: List<Int> = xs\n    return ys\n}\n",
                Parse,
                static tree =>
                {
                    NoDiagnostics(tree);
                    SyntaxTree bare = ParseBody("var xs: List<Int>\nlet y = 1");
                    Check.Equal(2, Statements(bare).Count);
                    Check.DoesNotContain("AGNI1101", Codes(bare));
                }),
            (
                "Nested generic close splits the shift and ends the statement",
                "let grid: Map<Text, List<Int>> = make()\nlet nested: List<List<Int>> = other()\nlet z = 1",
                ParseBody,
                static tree =>
                {
                    NoDiagnostics(tree);
                    Check.Equal(3, Statements(tree).Count);
                    SyntaxNode type = new BindingSyntax(Statements(tree)[0]).Type!;
                    Check.Equal(2, new TypeSyntax(type).Arguments.Count());
                    RoundTrips(tree);
                    SyntaxTree atLineEnd = Parse("fn f(xs: List<List<Int>>) -> List<List<Int>>\n{\n    return xs\n}\n");
                    NoDiagnostics(atLineEnd);
                    RoundTrips(atLineEnd);
                }),
        ];
        FunctionRows.Run(
            parsedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "If gives a value",
                static () =>
                {
                    SyntaxTree tree = ParseValue("if a > b { a } else { b }", out SyntaxNode value);
                    NoDiagnostics(tree);
                    Check.Equal(SyntaxKind.IfExpression, value.Kind);
                }),
            (
                "Only names fields and elements can be assigned",
                static () =>
                {
                    Check.Equal("AGNI1114", Codes(ParseBody("f(x) = 3")));
                    Check.Equal("AGNI1114", Codes(ParseBody("a + b += 1")));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "Let var and every assignment operator",
                static () =>
                {
                    SyntaxTree tree = ParseBody("let a: Int = 1\nvar b = 2\nb = 3\nb += 1\nb -= 1\nb *= 2\nb /= 2\nb %= 5\nitems[0].count = 4");
                    NoDiagnostics(tree);
                    List<SyntaxNode> statements = Statements(tree);
                    var let = new BindingSyntax(statements[0]);
                    Check.True(!let.IsChangeable, "let is fixed");
                    Check.Equal("Int", tree.TextOf(let.Type!));
                    Check.True(new BindingSyntax(statements[1]).IsChangeable, "var changes");
                    string[] operators = [.. statements.Skip(2).Select(s => tree.TextOf(new AssignmentSyntax(s).Operator))];
                    Check.SameItems(["=", "+=", "-=", "*=", "/=", "%=", "="], operators);
                    Check.Equal(SyntaxKind.FieldAccessExpression, new AssignmentSyntax(statements[8]).Target.Kind);
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }
}
