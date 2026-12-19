using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserStatementTests
{
    [Test(Smoke = true)]
    private static async Task Let_var_and_every_assignment_operator(CancellationToken cancellationToken)
    {
        await Task.Yield();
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
    }

    [Test]
    private static async Task Let_with_several_names(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let (low, high) = bounds(values)");
        NoDiagnostics(tree);
        Check.SameItems(["low", "high"], new BindingSyntax(Statements(tree)[0]).Names.Select(tree.TextOf));
    }

    [Test]
    private static async Task Return_with_and_without_a_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("if done {\n    return\n}\nreturn n * 2");
        NoDiagnostics(tree);
        List<SyntaxNode> statements = Statements(tree);
        SyntaxNode inner = new BlockSyntax(new IfSyntax((SyntaxNode)statements[0].Children[0]).Branches.First().Body).Statements.Single();
        Check.Equal(1, inner.Children.Count);
        Check.Equal(2, statements[1].Children.Count);
    }

    [Test]
    private static async Task While_with_break_and_continue(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("while i < 10 {\n    i += 1\n    if i == 3 {\n        continue\n    }\n    break\n}");
        NoDiagnostics(tree);
        var loop = new WhileSyntax(Statements(tree)[0]);
        Check.Equal("(i < 10)", Shape(tree, loop.Condition));
        List<SyntaxNode> body = [.. new BlockSyntax(loop.Body).Statements];
        Check.Equal(SyntaxKind.BreakStatement, body[2].Kind);
    }

    [Test]
    private static async Task For_over_a_range(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("for i in 1..21 {\n    print(fizz(i))\n}");
        NoDiagnostics(tree);
        var loop = new ForSyntax(Statements(tree)[0]);
        Check.Equal("i", tree.TextOf(loop.Name));
        Check.Equal("(1 .. 21)", Shape(tree, loop.Source));
    }

    [Test]
    private static async Task If_else_if_else_statement(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("if n < 0 {\n    print(\"neg\")\n} else if n == 0 {\n    print(\"zero\")\n}\nelse {\n    print(\"pos\")\n}");
        NoDiagnostics(tree);
        var branch = new IfSyntax((SyntaxNode)Statements(tree)[0].Children[0]);
        Check.Equal(2, branch.Branches.Count());
        Check.True(branch.ElseBody is not null, "has else");
    }

    [Test]
    private static async Task If_gives_a_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseValue("if a > b { a } else { b }", out SyntaxNode value);
        NoDiagnostics(tree);
        Check.Equal(SyntaxKind.IfExpression, value.Kind);
    }

    [Test]
    private static async Task Assert_and_mut_call(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("assert fizz(3) == \"Fizz\"\nmut prices.push(90)");
        NoDiagnostics(tree);
        List<SyntaxNode> statements = Statements(tree);
        Check.Equal(SyntaxKind.AssertStatement, statements[0].Kind);
        Check.Equal(SyntaxKind.MutCallStatement, statements[1].Kind);
        Check.Equal(SyntaxKind.CallExpression, ((SyntaxNode)statements[1].Children[1]).Kind);
    }

    [Test]
    private static async Task Only_names_fields_and_elements_can_be_assigned(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("AGNI1114", Codes(ParseBody("f(x) = 3")));
        Check.Equal("AGNI1114", Codes(ParseBody("a + b += 1")));
    }

    [Test]
    private static async Task Two_statements_on_one_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let a = 1 let b = 2");
        Check.Equal("AGNI1110", Codes(tree));
        Check.Equal(2, Statements(tree).Count);
    }

    [Test]
    private static async Task Generic_close_at_line_end_ends_the_statement(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn f(xs: List<Int>) -> List<Int> {\n    let ys: List<Int> = xs\n    return ys\n}\n");
        NoDiagnostics(tree);
        SyntaxTree bare = ParseBody("var xs: List<Int>\nlet y = 1");
        Check.Equal(2, Statements(bare).Count);
        Check.DoesNotContain("AGNI1101", Codes(bare));
    }

    [Test]
    private static async Task Nested_generic_close_splits_the_shift_and_ends_the_statement(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = ParseBody("let grid: Map<Text, List<Int>> = make()\nlet nested: List<List<Int>> = other()\nlet z = 1");
        NoDiagnostics(tree);
        Check.Equal(3, Statements(tree).Count);
        SyntaxNode type = new BindingSyntax(Statements(tree)[0]).Type!;
        Check.Equal(2, new TypeSyntax(type).Arguments.Count());
        RoundTrips(tree);
        SyntaxTree atLineEnd = Parse("fn f(xs: List<List<Int>>) -> List<List<Int>>\n{\n    return xs\n}\n");
        NoDiagnostics(atLineEnd);
        RoundTrips(atLineEnd);
    }
}
