using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserExpressionTests
{
    [Test]
    private static Task Parser_forms_and_sample_round_trips(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("parser syntax forms", Parser_syntax_forms),
                ("sample round trips diagnostics and cursor positions", ParserSampleTests.Sample_round_trips_diagnostics_and_cursor_positions),
            ],
            cancellationToken);

    private static Task Parser_syntax_forms(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Expressions", Expression_precedence_shapes_and_diagnostics),
                ("Statements", ParserStatementTests.Statement_shapes_and_diagnostics),
                ("Declarations", ParserItemTests.Top_level_items_and_diagnostics),
                ("Trailing commas and declaration boundaries", RulesParserTests.Trailing_commas_and_declaration_line_boundaries),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static Task Expression_precedence_shapes_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, (string Source, string Shape)[] Expressions)[] precedence =
        [
            (
                "Precedence or is looser than and",
                [
                    ("a or b and c", "(a or (b and c))"),
                    ("a and b or c", "((a and b) or c)"),
                ]),
            (
                "Precedence and is looser than not",
                [
                    ("not a and b", "((not a) and b)"),
                    ("not not a", "(not (not a))"),
                ]),
            (
                "Precedence not is looser than comparison",
                [
                    ("not a == b", "(not (a == b))"),
                ]),
            (
                "Precedence comparison is looser than range",
                [
                    ("i < 0..n", "(i < (0 .. n))"),
                ]),
            (
                "Precedence range is looser than bit or",
                [
                    ("a..b | c", "(a .. (b | c))"),
                ]),
            (
                "Precedence bit or xor and bind in that order",
                [
                    ("a | b ^ c", "(a | (b ^ c))"),
                    ("a ^ b & c", "(a ^ (b & c))"),
                ]),
            (
                "Precedence bit operators bind tighter than comparison",
                [
                    ("flags & 4 != 0", "((flags & 4) != 0)"),
                ]),
            (
                "Precedence bit and is looser than shift",
                [
                    ("a & b << c", "(a & (b << c))"),
                ]),
            (
                "Precedence shift is looser than sum",
                [
                    ("a << b + c", "(a << (b + c))"),
                    ("a >> b >> c", "((a >> b) >> c)"),
                ]),
            (
                "Precedence sum is looser than product and both lean left",
                [
                    ("a + b * c", "(a + (b * c))"),
                    ("a - b - c", "((a - b) - c)"),
                    ("a / b % c", "((a / b) % c)"),
                ]),
            (
                "Precedence product is looser than unary",
                [
                    ("-a * b", "((- a) * b)"),
                    ("~a & b", "((~ a) & b)"),
                ]),
            (
                "Precedence unary is looser than postfix",
                [
                    ("-f(x).y[0]", "(- f(x).y[0])"),
                    ("-parse(t)?.length", "(- parse(t)?.length)"),
                ]),
            (
                "Await applies before the question mark",
                [
                    ("await f(x)?", "((await f(x)))?"),
                ]),
        ];
        FunctionRows.Run(
            precedence,
            static row => row.Label,
            static row =>
        {
            foreach ((string source, string shape) in row.Expressions)
            {
                Check.Equal(shape, ValueShape(source), source);
            }
        },
            cancellationToken);

        (string Label, string Source, Action<SyntaxTree> Verify)[] parsedSources =
        [
            (
                "Literals of every kind",
                "let a = 42\nlet b = 0xFF\nlet c = 3.14\nlet d = \"tea\"\nlet e = true\nlet f = false",
                static tree =>
                {
                    NoDiagnostics(tree);
                    List<SyntaxNode> statements = Statements(tree);
                    Check.Equal(6, statements.Count);
                    foreach (SyntaxNode statement in statements)
                    {
                        Check.Equal(SyntaxKind.LiteralExpression, new BindingSyntax(statement).Value.Kind);
                    }

                    Check.Equal(255UL, new BindingSyntax(statements[1]).Value.FirstToken.Token.IntegerValue);
                }),
            (
                "List and map literals including empty ones",
                "let a = [1, 2, 3]\nlet b = []\nlet c = [\"tea\": 4, \"milk\": 2]\nlet d = [:]\nlet e = [\n    1,\n    2\n]",
                static tree =>
                {
                    NoDiagnostics(tree);
                    List<SyntaxNode> values = [.. Statements(tree).Select(s => new BindingSyntax(s).Value)];
                    Check.Equal(3, new CollectionSyntax(values[0]).Elements.Count());
                    Check.Equal(0, new CollectionSyntax(values[1]).Elements.Count());
                    Check.True(new CollectionSyntax(values[2]).IsMap, "c is a map");
                    Check.Equal(2, new CollectionSyntax(values[2]).Entries.Count());
                    Check.True(new CollectionSyntax(values[3]).IsMap, "[:] is a map");
                    Check.Equal(2, new CollectionSyntax(values[4]).Elements.Count());
                }),
            (
                "Line ending in a comparison continues",
                "let big = a >\n    b\nlet next = 1",
                static tree =>
                {
                    NoDiagnostics(tree);
                    Check.Equal(2, Statements(tree).Count);
                    Check.Equal("(a > b)", Shape(tree, new BindingSyntax(Statements(tree)[0]).Value));
                    RoundTrips(tree);
                }),
            (
                "Line ending in a shift continues",
                "let small = a >>\n    2\nlet next = 1",
                static tree =>
                {
                    NoDiagnostics(tree);
                    Check.Equal("(a >> 2)", Shape(tree, new BindingSyntax(Statements(tree)[0]).Value));
                    Check.Equal(2, Statements(tree).Count);
                }),
        ];
        FunctionRows.Run(
            parsedSources,
            static row => row.Label,
            static row => row.Verify(ParseBody(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Postfix call field index and question mark",
                static () =>
                {
                    SyntaxTree tree = ParseValue("orders[i].lines.get(\"tea\")?", out SyntaxNode value);
                    NoDiagnostics(tree);
                    Check.Equal(SyntaxKind.TryExpression, value.Kind);
                    var call = new CallSyntax((SyntaxNode)value.Children[0]);
                    var field = new FieldAccessSyntax(call.Callee);
                    Check.Equal("get", tree.TextOf(field.Name));
                    Check.Equal(SyntaxKind.IndexExpression, new FieldAccessSyntax(field.Target).Target.Kind);
                    Check.Equal(1, call.Arguments.Count());
                }),
            (
                "Ranges do not chain",
                static () =>
                {
                    Check.Equal("AGNI1111", Codes(ParseValue("1..2..3", out _)));
                }),
            (
                "Interpolated text keeps pieces and inserted values",
                static () =>
                {
                    SyntaxTree tree = ParseValue("\"total {a + b} for {name(\"x {y}\")}!\"", out SyntaxNode value);
                    NoDiagnostics(tree);
                    var text = new TextSyntax(value);
                    Check.Equal(3, text.Pieces.Count());
                    List<SyntaxNode> inserted = [.. text.Inserted];
                    Check.Equal("(a + b)", Shape(tree, inserted[0]));
                    Check.Equal(SyntaxKind.CallExpression, inserted[1].Kind);
                    RoundTrips(tree);
                }),
            (
                "Parentheses and call arguments with names and markers",
                static () =>
                {
                    Check.Equal("((a + b) * c)", ValueShape("(a + b) * c"));
                    SyntaxTree tree = ParseValue("Line(name: \"tea\", cents: 250, mut list, owned order)", out SyntaxNode value);
                    NoDiagnostics(tree);
                    List<ArgumentSyntax> arguments = [.. new CallSyntax(value).Arguments];
                    Check.Equal("name", tree.TextOf(arguments[0].Label!));
                    Check.Equal("mut", tree.TextOf(arguments[2].Marker!));
                    Check.Equal("owned", tree.TextOf(arguments[3].Marker!));
                    Check.True(arguments[3].Label is null, "no label");
                }),
            (
                "Smallest int only when negated",
                static () =>
                {
                    Check.Equal(string.Empty, Codes(ParseValue("-9223372036854775808", out _)));
                    Check.Equal("AGNI1007", Codes(ParseValue("9223372036854775808", out _)));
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
                "Comparisons do not chain",
                static () =>
                {
                    SyntaxTree tree = ParseValue("a < b < c", out _);
                    Check.Equal("AGNI1107", Codes(tree));
                    Check.Equal(26, tree.Diagnostics[0].Location.Span.Start);
                    RoundTrips(tree);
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
