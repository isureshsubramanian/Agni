using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserExpressionTests
{
    [Test]
    private static async Task Precedence_or_is_looser_than_and(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a or (b and c))", ValueShape("a or b and c"));
        Check.Equal("((a and b) or c)", ValueShape("a and b or c"));
    }

    [Test]
    private static async Task Precedence_and_is_looser_than_not(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("((not a) and b)", ValueShape("not a and b"));
        Check.Equal("(not (not a))", ValueShape("not not a"));
    }

    [Test]
    private static async Task Precedence_not_is_looser_than_comparison(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(not (a == b))", ValueShape("not a == b"));
    }

    [Test]
    private static async Task Precedence_comparison_is_looser_than_range(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(i < (0 .. n))", ValueShape("i < 0..n"));
    }

    [Test]
    private static async Task Precedence_range_is_looser_than_bit_or(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a .. (b | c))", ValueShape("a..b | c"));
    }

    [Test]
    private static async Task Precedence_bit_or_xor_and_bind_in_that_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a | (b ^ c))", ValueShape("a | b ^ c"));
        Check.Equal("(a ^ (b & c))", ValueShape("a ^ b & c"));
    }

    [Test]
    private static async Task Precedence_bit_operators_bind_tighter_than_comparison(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("((flags & 4) != 0)", ValueShape("flags & 4 != 0"));
    }

    [Test]
    private static async Task Precedence_bit_and_is_looser_than_shift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a & (b << c))", ValueShape("a & b << c"));
    }

    [Test]
    private static async Task Precedence_shift_is_looser_than_sum(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a << (b + c))", ValueShape("a << b + c"));
        Check.Equal("((a >> b) >> c)", ValueShape("a >> b >> c"));
    }

    [Test]
    private static async Task Precedence_sum_is_looser_than_product_and_both_lean_left(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(a + (b * c))", ValueShape("a + b * c"));
        Check.Equal("((a - b) - c)", ValueShape("a - b - c"));
        Check.Equal("((a / b) % c)", ValueShape("a / b % c"));
    }

    [Test]
    private static async Task Precedence_product_is_looser_than_unary(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("((- a) * b)", ValueShape("-a * b"));
        Check.Equal("((~ a) & b)", ValueShape("~a & b"));
    }

    [Test]
    private static async Task Precedence_unary_is_looser_than_postfix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("(- f(x).y[0])", ValueShape("-f(x).y[0]"));
        Check.Equal("(- parse(t)?.length)", ValueShape("-parse(t)?.length"));
    }

    [Test]
    private static async Task Await_applies_before_the_question_mark(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("((await f(x)))?", ValueShape("await f(x)?"));
    }

    [Test]
    private static async Task Postfix_call_field_index_and_question_mark(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseValue("orders[i].lines.get(\"tea\")?", out SyntaxNode value);
        NoDiagnostics(tree);
        Check.Equal(SyntaxKind.TryExpression, value.Kind);
        var call = new CallSyntax((SyntaxNode)value.Children[0]);
        var field = new FieldAccessSyntax(call.Callee);
        Check.Equal("get", tree.TextOf(field.Name));
        Check.Equal(SyntaxKind.IndexExpression, new FieldAccessSyntax(field.Target).Target.Kind);
        Check.Equal(1, call.Arguments.Count());
    }

    [Test(Smoke = true)]
    private static async Task Comparisons_do_not_chain(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseValue("a < b < c", out _);
        Check.Equal("AGNI1107", Codes(tree));
        Check.Equal(26, tree.Diagnostics[0].Location.Span.Start);
        RoundTrips(tree);
    }

    [Test]
    private static async Task Ranges_do_not_chain(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("AGNI1111", Codes(ParseValue("1..2..3", out _)));
    }

    [Test]
    private static async Task Literals_of_every_kind(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let a = 42\nlet b = 0xFF\nlet c = 3.14\nlet d = \"tea\"\nlet e = true\nlet f = false");
        NoDiagnostics(tree);
        List<SyntaxNode> statements = Statements(tree);
        Check.Equal(6, statements.Count);
        foreach (SyntaxNode statement in statements)
        {
            Check.Equal(SyntaxKind.LiteralExpression, new BindingSyntax(statement).Value.Kind);
        }

        Check.Equal(255UL, new BindingSyntax(statements[1]).Value.FirstToken.Token.IntegerValue);
    }

    [Test]
    private static async Task Interpolated_text_keeps_pieces_and_inserted_values(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseValue("\"total {a + b} for {name(\"x {y}\")}!\"", out SyntaxNode value);
        NoDiagnostics(tree);
        var text = new TextSyntax(value);
        Check.Equal(3, text.Pieces.Count());
        List<SyntaxNode> inserted = [.. text.Inserted];
        Check.Equal("(a + b)", Shape(tree, inserted[0]));
        Check.Equal(SyntaxKind.CallExpression, inserted[1].Kind);
        RoundTrips(tree);
    }

    [Test]
    private static async Task List_and_map_literals_including_empty_ones(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let a = [1, 2, 3]\nlet b = []\nlet c = [\"tea\": 4, \"milk\": 2]\nlet d = [:]\nlet e = [\n    1,\n    2\n]");
        NoDiagnostics(tree);
        List<SyntaxNode> values = [.. Statements(tree).Select(s => new BindingSyntax(s).Value)];
        Check.Equal(3, new CollectionSyntax(values[0]).Elements.Count());
        Check.Equal(0, new CollectionSyntax(values[1]).Elements.Count());
        Check.True(new CollectionSyntax(values[2]).IsMap, "c is a map");
        Check.Equal(2, new CollectionSyntax(values[2]).Entries.Count());
        Check.True(new CollectionSyntax(values[3]).IsMap, "[:] is a map");
        Check.Equal(2, new CollectionSyntax(values[4]).Elements.Count());
    }

    [Test]
    private static async Task Parentheses_and_call_arguments_with_names_and_markers(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("((a + b) * c)", ValueShape("(a + b) * c"));
        SyntaxTree tree = ParseValue("Line(name: \"tea\", cents: 250, mut list, owned order)", out SyntaxNode value);
        NoDiagnostics(tree);
        List<ArgumentSyntax> arguments = [.. new CallSyntax(value).Arguments];
        Check.Equal("name", tree.TextOf(arguments[0].Label!));
        Check.Equal("mut", tree.TextOf(arguments[2].Marker!));
        Check.Equal("owned", tree.TextOf(arguments[3].Marker!));
        Check.True(arguments[3].Label is null, "no label");
    }

    [Test]
    private static async Task Smallest_int_only_when_negated(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal(string.Empty, Codes(ParseValue("-9223372036854775808", out _)));
        Check.Equal("AGNI1007", Codes(ParseValue("9223372036854775808", out _)));
    }

    [Test]
    private static async Task Line_ending_in_a_comparison_continues(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let big = a >\n    b\nlet next = 1");
        NoDiagnostics(tree);
        Check.Equal(2, Statements(tree).Count);
        Check.Equal("(a > b)", Shape(tree, new BindingSyntax(Statements(tree)[0]).Value));
        RoundTrips(tree);
    }

    [Test]
    private static async Task Line_ending_in_a_shift_continues(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let small = a >>\n    2\nlet next = 1");
        NoDiagnostics(tree);
        Check.Equal("(a >> 2)", Shape(tree, new BindingSyntax(Statements(tree)[0]).Value));
        Check.Equal(2, Statements(tree).Count);
    }
}
