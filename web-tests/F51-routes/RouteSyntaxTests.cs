using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Web.Tests.Groundwork;

namespace Agni.Web.Tests.Routes;

internal static class RouteSyntaxTests
{
    [Test]
    private static Task Route_lines_are_read_and_laid_out_without_losing_a_character(CancellationToken cancellationToken)
    {
        (string Written, string Laid, string Method, string Address, string Access, string? Needs, string? Limits)[] rows =
        [
            ("get   \"/items/{id}\"  access public\nfn a(id: Int) {\n}\n", "get \"/items/{id}\" access public\nfn a(id: Int) {}\n",
                "get", "\"/items/{id}\"", "access public", null, null),
            ("get \"/items?word={word}\" access public with rows:200\nfn a(word: Text?) {\n}\n", "get \"/items?word={word}\" access public with rows: 200\nfn a(word: Text?) {}\n",
                "get", "\"/items?word={word}\"", "access public", null, "with rows:200"),
            ("delete \"/items/{id}\" access Manager needs fresh,device\npub fn a(id: Int) {\n}\n", "delete \"/items/{id}\" access Manager needs fresh, device\npub fn a(id: Int) {}\n",
                "delete", "\"/items/{id}\"", "access Manager", "needs fresh,device", null),
            ("put \"/items/{id}/stock\" access Staff or  key StockFeed with body: 10_000_000 , seconds: 60\nasync fn a(id: Int) {\n}\n",
                "put \"/items/{id}/stock\" access Staff or key StockFeed with body: 10_000_000, seconds: 60\nasync fn a(id: Int) {}\n",
                "put", "\"/items/{id}/stock\"", "access Staff or  key StockFeed", null, "with body: 10_000_000 , seconds: 60"),
            (RouteCode.Part("syntax", "written"), RouteCode.Part("syntax", "laid"),
                "post", "\"/contact\"", "access public", null, "with per_minute: 10"),
            ("fn b() {\n}\nget \"/\" access signed_in\r\nfn a() {\n}\n", "fn b() {}\n\nget \"/\" access signed_in\nfn a() {}\n",
                "get", "\"/\"", "access signed_in", null, null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SyntaxTree tree = Parser.Parse(new SourceFile("route.agni", row.Written));
            Check.Equal(0, tree.Diagnostics.Count, DiagnosticText.Format(tree.Diagnostics));
            Check.Equal(row.Written, string.Concat(tree.Root.DescendantTokens().Select(token => row.Written[token.FullSpan.Start..token.FullSpan.End])), "every character");
            SyntaxNode function = tree.Root.ChildNodes().Last(static n => n.Kind == SyntaxKind.FunctionDeclaration);
            RouteLineSyntax line = RouteLineSyntax.Of(function) ?? throw new CheckFailedException("no route line in " + row.Written);
            Check.Equal(row.Method, tree.TextOf(line.Method), "method");
            Check.Equal(row.Address, tree.TextOf(line.Address), "address");
            Check.Equal(row.Access, tree.TextOf(line.Access!), "access");
            Check.Equal(row.Needs, line.Needs is { } needs ? tree.TextOf(needs) : null, "needs");
            Check.Equal(row.Limits, line.Limits is { } limits ? tree.TextOf(limits) : null, "limits");
            Check.Equal("a", tree.TextOf(new FunctionSyntax(function).Name), "function name");
            FormatResult laid = Formatter.FormatText(row.Written);
            Check.True(laid.IsFormatted, laid.Reason ?? string.Empty);
            Check.Equal(row.Laid, laid.Text, "layout");
            Check.Equal(row.Laid, Formatter.FormatText(laid.Text).Text, "layout again");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Lines_that_are_almost_routes_say_what_is_wrong(CancellationToken cancellationToken)
    {
        (string Start, string Code, string Says)[] rows =
        [
            (" get \"/a\" access public", "AGNI1106", "at the very start of the line"),
            ("Post \"/a\" access public", "AGNI1106", "'post' in small letters"),
            ("patch \"/a\" access public", "AGNI1106", "get, post, put or delete"),
            ("get \"/a\" access public\nget \"/b\" access public", "AGNI3880", "A function answers one route"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Diagnostic error = Parser.Parse(new SourceFile("route.agni", row.Start + "\nfn a() {\n}\n")).Diagnostics.Single();
            Check.Equal(row.Code, error.Code, row.Start);
            Check.Contains(row.Says, error.Message);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Words_of_route_lines_stay_free_as_names(CancellationToken cancellationToken)
    {
        string source = RouteCode.Sample("words");
        using CompiledCode code = await CompiledCode.Compile("route_words", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(6L, (long)code.Call("get", 1L, 2L, 3L)!, "get(1, 2, 3)");
        Check.Equal("nkps", (string)code.Call("header", "n", "k", "p", "s")!, "header");
        Check.Equal(0, RouteCode.Errors((await RouteCode.CheckAsync(source, cancellationToken).ConfigureAwait(false)).AllDiagnostics).Length, "web program");
    }
}
