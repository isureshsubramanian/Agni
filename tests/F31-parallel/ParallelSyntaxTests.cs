using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Parallel;

internal static class ParallelSyntaxTests
{
    private const string Head = "async fn main() {\n";

    private static SyntaxTree Parse(string text) => Parser.Parse(new SourceFile("parallel.agni", text));

    private static string Body(params string[] lines) => Head + string.Concat(lines.Select(line => "    " + line + "\n")) + "}\n";

    private static List<SyntaxNode> All(SyntaxTree tree, SyntaxKind kind) =>
        [.. tree.Root.DescendantNodesAndSelf().Where(node => node.Kind == kind)];

    private static string Texts(SyntaxTree tree, IEnumerable<SyntaxElement> elements) => string.Join(" | ", elements.Select(tree.TextOf));

    private static string ParseCodes(SyntaxTree tree) => string.Join(",", tree.Diagnostics.Select(d => d.Code));

    [Test]
    private static async Task Parallel_and_let_pattern_parse_and_round_trip(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Formatted, Action<SyntaxTree> Verify)[] rows =
        [
            ("two items bound to two names",
                Body("let (a, b) = await parallel { total(xs), count(xs) }"),
                Body("let (a, b) = await parallel { total(xs), count(xs) }"),
                static tree =>
                {
                    Check.Equal("a | b", Texts(tree, new LetPatternSyntax(All(tree, SyntaxKind.LetPattern).Single()).Parts), "names");
                    Check.Equal("total(xs) | count(xs)", Texts(tree, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items), "items");
                    Check.Equal(SyntaxKind.UnaryExpression, new BindingSyntax(All(tree, SyntaxKind.LetStatement).Single()).Value.Kind, "await wraps the block");
                }),
            ("underscore and three names",
                Body("let (a, _, c) = await parallel { f(), g(), h() }"),
                Body("let (a, _, c) = await parallel { f(), g(), h() }"),
                static tree =>
                {
                    Check.Equal("a | _ | c", Texts(tree, new LetPatternSyntax(All(tree, SyntaxKind.LetPattern).Single()).Parts), "parts");
                    Check.SameItems(["a", "c"], new BindingSyntax(All(tree, SyntaxKind.LetStatement).Single()).Names.Select(tree.TextOf));
                }),
            ("one per line with a trailing comma stays as it is",
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs),", "}", "print(a + b)"),
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs),", "}", "print(a + b)"),
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items")),
            ("one per line without a trailing comma gets one",
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs)", "}"),
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs),", "}"),
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items")),
            ("one line drops a trailing comma and spaces as lists do",
                Body("await parallel{save(a),save(b),}"),
                Body("await parallel { save(a), save(b) }"),
                static tree => Check.Equal(SyntaxKind.ExpressionStatement, All(tree, SyntaxKind.ExpressionStatement).Single().Kind, "a line of its own")),
            ("items after the first line go one per line",
                Body("let (a, b) = await parallel { total(xs),", "count(xs) }"),
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs),", "}"),
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items")),
            ("comments inside a block are kept",
                Body("let (a, b) = await parallel {", "    total(xs),", "    " + new string('/', 2) + " the slow one", "    count(xs),", "}"),
                Body("let (a, b) = await parallel {", "    total(xs),", "    " + new string('/', 2) + " the slow one", "    count(xs),", "}"),
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items")),
            ("items may hold lists, maps and function values",
                Body("let (a, b) = await parallel { sum([1, 2, 3]), apply(fn(n: Int) -> Int { n + 1 }, [\"k\": 2]) }"),
                Body("let (a, b) = await parallel { sum([1, 2, 3]), apply(fn(n: Int) -> Int { n + 1 }, [\"k\": 2]) }"),
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items")),
            ("parallel for on one line",
                Body("let totals = await parallel for order in orders { total(order) }"),
                Body("let totals = await parallel for order in orders { total(order) }"),
                static tree =>
                {
                    var loop = new ParallelForSyntax(All(tree, SyntaxKind.ParallelForExpression).Single());
                    Check.Equal("order", tree.TextOf(loop.Name), "name");
                    Check.Equal("orders", tree.TextOf(loop.Source), "source");
                    Check.Equal(SyntaxKind.Block, loop.Body.Kind, "body");
                }),
            ("parallel for over several lines",
                Body("let totals = await parallel for order in orders.filter(fn(o: Order) -> Bool { o.open }) {", "total(order)", "}"),
                Body("let totals = await parallel for order in orders.filter(fn(o: Order) -> Bool { o.open }) {", "    total(order)", "}"),
                static tree => Check.Equal("total(order)", tree.TextOf(new BlockSyntax(new ParallelForSyntax(All(tree, SyntaxKind.ParallelForExpression).Single()).Body).Statements.Single()), "body line")),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await TestRows.RunAsync(
                row.Label,
                _ =>
                {
                    SyntaxTree tree = Parse(row.Source);
                    Check.True(tree.Diagnostics.Count == 0, "no diagnostics: " + DiagnosticText.Format(tree.Diagnostics));
                    Check.Equal(row.Source, tree.Rebuild(), "the tree keeps every character");
                    row.Verify(tree);
                    FormatResult formatted = Formatter.FormatText(row.Source);
                    Check.True(formatted.IsFormatted, "formatted: " + formatted.Reason);
                    Check.Equal(row.Formatted, formatted.Text, "formatted text");
                    Check.Equal(row.Formatted, Formatter.FormatText(row.Formatted).Text, "formatting twice changes nothing");
                    return Task.CompletedTask;
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Parallel_syntax_errors_recover(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Codes, Action<SyntaxTree> Verify)[] rows =
        [
            ("missing comma between items on one line",
                Body("let (a, b) = await parallel { total(xs) count(xs) }", "print(a)"),
                DiagnosticCodes.MissingToken.Code,
                static tree => Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "both items kept")),
            ("missing closing brace stops at the next statement line",
                Body("let (a, b) = await parallel {", "    total(xs),", "    count(xs)", "print(a)") + "\nfn later() {\n    print(1)\n}\n",
                DiagnosticCodes.MissingClosingBracket.Code,
                static tree =>
                {
                    Check.Equal(2, new ParallelSyntax(All(tree, SyntaxKind.ParallelExpression).Single()).Items.Count(), "items");
                    Check.Equal(2, All(tree, SyntaxKind.FunctionDeclaration).Count, "the next function still parses");
                }),
            ("an empty item and a stray token",
                Body("let (a, b) = await parallel { , total(xs) }", "let c = await parallel { total(xs) = 3, count(xs) }"),
                DiagnosticCodes.ExpectedExpression.Code + "," + DiagnosticCodes.UnexpectedToken.Code,
                static tree => Check.Equal(2, All(tree, SyntaxKind.ParallelExpression).Count, "both blocks kept")),
            ("let pattern with one name, with types, or a type after it",
                Body("let (a) = f()", "let (a: Int, b) = await parallel { f(), g() }", "let (a, b): Pair = await parallel { f(), g() }"),
                DiagnosticCodes.MissingToken.Code + "," + DiagnosticCodes.UnexpectedToken.Code + "," + DiagnosticCodes.UnexpectedToken.Code,
                static tree => Check.Equal(3, All(tree, SyntaxKind.LetPattern).Count, "patterns kept")),
            ("parallel for without in and without a block",
                Body("let t = await parallel for order orders { total(order) }", "let u = await parallel for x in xs", "print(t)"),
                DiagnosticCodes.MissingToken.Code + "," + DiagnosticCodes.MissingToken.Code,
                static tree => Check.Equal(2, All(tree, SyntaxKind.ParallelForExpression).Count, "both kept")),
            ("the checker still refuses parallel and let patterns until their checks land",
                Body("let (a, b) = await parallel { total(xs), count(xs) }"),
                string.Empty,
                static tree =>
                {
                    CheckedFile file = CheckText(tree.File.Text);
                    Check.True(file.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.NotYetSupported.Code), "not yet supported: " + Codes(file));
                    CheckedFile alone = CheckText("async fn f() -> Int {\n    1\n}\n\nasync fn main() {\n    await parallel { f(), f() }\n}\n");
                    Check.True(alone.AllDiagnostics.Any(d => d.Code == DiagnosticCodes.NotYetSupported.Code && d.Message.Contains("'parallel'", StringComparison.Ordinal)), "parallel refused: " + Codes(alone));
                    CheckedFile each = CheckText("async fn f(n: Int) -> Int {\n    return n\n}\n\nasync fn main() {\n    let all = await parallel for x in [1, 2] { f(x) }\n    print(\"done\")\n}\n");
                    Check.Equal(DiagnosticCodes.NotYetSupported.Code, Codes(each), "parallel for refused");
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await TestRows.RunAsync(
                row.Label,
                _ =>
                {
                    SyntaxTree tree = Parse(row.Source);
                    Check.Equal(row.Codes, ParseCodes(tree), "codes: " + DiagnosticText.Format(tree.Diagnostics));
                    Check.Equal(row.Source, tree.Rebuild(), "the tree keeps every character");
                    row.Verify(tree);
                    return Task.CompletedTask;
                },
                cancellationToken).ConfigureAwait(false);
        }
    }
}
