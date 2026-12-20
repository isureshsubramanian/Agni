using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Keepers;

internal static class KeeperSyntaxTests
{
    private const string StockKeeper =
        "pub keeper Stock {\n    var on_hand: Int\n    var reserved: Int\n\n    invariant on_hand >= 0\n    invariant reserved <= on_hand\n\n"
        + "    fn available() -> Int {\n        return on_hand - reserved\n    }\n\n    mut fn take(count: Int) {\n        on_hand -= count\n    }\n}\n";

    [Test(Smoke = true)]
    private static async Task Keeper_and_with_parse_and_round_trip(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string? Messy, SyntaxKind[] Kinds)[] rows =
        [
            ("members one after another",
                "keeper Counter {\n    var count: Int\n    invariant count >= 0\n    var limit: Int\n    fn left() -> Int {\n        return limit - count\n    }\n}\n",
                "keeper   Counter{var count:Int\ninvariant count>=0\n      var limit:Int\nfn left()->Int{ return limit-count }\n}\n",
                [SyntaxKind.KeeperDeclaration, SyntaxKind.KeeperField]),
            ("fields, invariants and functions in groups",
                StockKeeper,
                "pub keeper Stock {\nvar on_hand:Int\n  var reserved : Int\n\n\n invariant on_hand>=0\ninvariant reserved<=on_hand\n\n"
                + "fn available()->Int{\nreturn on_hand-reserved\n}\n\n\nmut fn take(count:Int){\non_hand-=count\n}\n}\n",
                [SyntaxKind.KeeperDeclaration, SyntaxKind.KeeperField, SyntaxKind.KeeperInvariant, SyntaxKind.FunctionDeclaration]),
            ("brace on the next line and collection fields",
                "keeper Shelf {\n    var items: List<Text>\n    var counts: Map<Text, Int>\n}\n",
                "keeper Shelf\n{\n    var items: List<Text>\n    var counts: Map<Text,Int>\n}\n",
                [SyntaxKind.KeeperDeclaration, SyntaxKind.KeeperField, SyntaxKind.TypeArgumentList]),
            ("with statement",
                "fn main() {\n    with stock {\n        print(\"visiting\")\n    }\n}\n",
                "fn main() {\nwith stock{\nprint(\"visiting\")}\n}\n",
                [SyntaxKind.WithStatement, SyntaxKind.Block]),
            ("with two keepers",
                "fn move(from: Stock, to: Stock) {\n    with from, to {\n        print(\"moving\")\n    }\n}\n",
                "fn move(from: Stock, to: Stock) {\n    with from ,to   {\n        print(\"moving\")\n    }\n}\n",
                [SyntaxKind.WithStatement]),
            ("with three keepers",
                "fn f() {\n    with a, b, c {\n        print(\"x\")\n    }\n}\n",
                "fn f() {\n    with a,b,c {\n        print(\"x\")\n    }\n}\n",
                [SyntaxKind.WithStatement]),
            ("with as a let value on one line",
                "fn main() {\n    let n = with stock { 1 }\n    print(n)\n}\n",
                "fn main() {\n    let n = with stock {1}\n    print(n)\n}\n",
                [SyntaxKind.WithExpression, SyntaxKind.LetStatement]),
            ("with as a returned value over several lines",
                "fn count(stock: Stock) -> Int {\n    return with stock {\n        let n = 2\n        n + 1\n    }\n}\n",
                null,
                [SyntaxKind.WithExpression, SyntaxKind.ReturnStatement]),
            ("with as an argument",
                "fn main() {\n    print(with stock { 3 })\n}\n",
                null,
                [SyntaxKind.WithExpression, SyntaxKind.Argument]),
            ("with inside an if and a loop, with early exits",
                "fn f(xs: List<Int>) {\n    for x in xs {\n        if x > 0 {\n            with stock {\n                if x > 5 {\n                    break\n                }\n\n                continue\n            }\n        }\n    }\n}\n",
                null,
                [SyntaxKind.WithStatement, SyntaxKind.BreakStatement, SyntaxKind.ContinueStatement]),
            ("a field path is kept for the checker to judge",
                "fn f() {\n    with order.stock {\n        print(\"x\")\n    }\n}\n",
                null,
                [SyntaxKind.WithStatement, SyntaxKind.FieldAccessExpression]),
            ("keeper next to a record and a function",
                "record Line {\n    name: Text\n}\n\nkeeper Till {\n    var total: Int\n    invariant total >= 0\n}\n\nfn main() {}\n",
                "record Line { name: Text }\nkeeper Till {\n  var total: Int\n  invariant total >= 0\n}\nfn main() {}\n",
                [SyntaxKind.RecordDeclaration, SyntaxKind.KeeperDeclaration, SyntaxKind.FunctionDeclaration]),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SyntaxTree tree = Parser.Parse(new SourceFile("keeper.agni", row.Source));
                Check.Equal(0, tree.Diagnostics.Count, DiagnosticText.Format(tree.Diagnostics));
                Check.Equal(row.Source, tree.Rebuild(), "the tree keeps every character");
                HashSet<SyntaxKind> kinds = [.. tree.Root.DescendantNodesAndSelf().Select(n => n.Kind)];
                foreach (SyntaxKind kind in row.Kinds)
                {
                    Check.True(kinds.Contains(kind), $"the tree has a {kind} node");
                }

                Same(row.Source, row.Source);
                if (row.Messy is not null)
                {
                    SyntaxTree messy = Parser.Parse(new SourceFile("messy.agni", row.Messy));
                    Check.Equal(0, messy.Diagnostics.Count, "messy: " + DiagnosticText.Format(messy.Diagnostics));
                    Check.Equal(row.Messy, messy.Rebuild(), "messy: the tree keeps every character");
                    Same(row.Source, row.Messy);
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }

        KeeperSyntax keeper = new(Parser.Parse(new SourceFile("stock.agni", StockKeeper)).Root.ChildNodes().First());
        Check.True(keeper.IsPublic, "pub is read");
        Check.Equal("on_hand,reserved", string.Join(",", keeper.Fields.Select(f => f.Name is { } name ? StockKeeper[name.Span.Start..name.Span.End] : "?")), "field names");
        Check.Equal(2, keeper.Invariants.Count(), "invariants");
        Check.Equal(2, keeper.Functions.Count(), "functions");

        CheckedFile refused = CheckText(StockKeeper + "\nfn main() {\n    with stock {\n        print(\"x\")\n    }\n}\n");
        Check.True(refused.HasErrors, "keepers are refused until the checker knows them");
        Check.True(
            refused.AllDiagnostics.All(d => d.Code == DiagnosticCodes.NotYetSupported.Code),
            "only not-yet-supported errors: " + DiagnosticText.Format(refused.AllDiagnostics));
        Check.Equal(2, refused.AllDiagnostics.Count(), "one for the keeper and one for the with block");
    }

    [Test]
    private static async Task Keeper_syntax_errors_recover(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Codes, string? FixedSource)[] rows =
        [
            ("a field without var",
                "keeper S {\n    on_hand: Int\n}\n\nfn main() {}\n",
                "AGNI1102",
                "keeper S {\n    var on_hand: Int\n}\n\nfn main() {}\n"),
            ("a line that is not a member",
                "keeper S {\n    var a: Int\n    42\n}\n\nfn main() {}\n",
                "AGNI1151",
                null),
            ("commas between members",
                "keeper S {\n    var a: Int,\n    var b: Int\n}\n\nfn main() {}\n",
                "AGNI1101",
                "keeper S {\n    var a: Int\n    var b: Int\n}\n\nfn main() {}\n"),
            ("an invariant written with '='",
                "keeper S {\n    var a: Int\n    invariant a = 0\n}\n\nfn main() {}\n",
                "AGNI1101",
                "keeper S {\n    var a: Int\n    invariant a == 0\n}\n\nfn main() {}\n"),
            ("a field with a starting value",
                "keeper S {\n    var a: Int = 0\n    var b: Int\n}\n\nfn main() {}\n",
                "AGNI1110",
                null),
            ("an unclosed keeper before a function",
                "keeper S {\n    var a: Int\n\nfn main() {}\n",
                "AGNI1103",
                null),
            ("with and no name",
                "fn main() {\n    with {\n        print(\"x\")\n    }\n}\n",
                "AGNI1104",
                null),
            ("with and a stray word",
                "fn main() {\n    with a b {\n        print(\"x\")\n    }\n}\n",
                "AGNI1101",
                null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                SyntaxTree tree = Parser.Parse(new SourceFile("broken.agni", row.Source));
                Check.Equal(row.Source, tree.Rebuild(), "the tree keeps every character");
                Check.Equal(row.Codes, string.Join(",", tree.Diagnostics.Select(d => d.Code)), "codes: " + DiagnosticText.Format(tree.Diagnostics));
                Check.True(
                    tree.Root.DescendantNodesAndSelf().Any(n => n.Kind == SyntaxKind.FunctionDeclaration),
                    "the function after the broken part is still read");
                Check.True(!Formatter.FormatText(row.Source).IsFormatted, "broken code is not formatted");
                if (row.FixedSource is not null)
                {
                    Diagnostic error = tree.Diagnostics[0];
                    Check.True(error.Fixes.Count == 1, "one fix is offered");
                    TextEdit edit = error.Fixes[0].Edits[0];
                    string repaired = row.Source[..edit.Location.Span.Start] + edit.Replacement + row.Source[edit.Location.Span.End..];
                    Check.Equal(row.FixedSource, repaired, "fixed text");
                    Check.Equal(0, Parser.Parse(new SourceFile("fixed.agni", repaired)).Diagnostics.Count, "the fixed text parses");
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }
}
