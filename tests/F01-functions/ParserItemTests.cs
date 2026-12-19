using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserItemTests
{
    [Test]
    private static Task Top_level_items_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<SyntaxTree> Verify)[] parsedSources =
        [
            (
                "Function with markers and return type",
                "fn add_stock(mut inventory: Inventory, owned item: Text, amount: Int) -> Result<Nothing, StockError> {\n    return Ok()\n}\n",
                static tree =>
                {
                    NoDiagnostics(tree);
                    FunctionSyntax function = new FileSyntax(tree.Root).Functions.Single();
                    Check.Equal("add_stock", tree.TextOf(function.Name));
                    List<ParameterSyntax> parameters = [.. function.Parameters];
                    Check.Equal(3, parameters.Count);
                    Check.Equal("mut", tree.TextOf(parameters[0].Marker!));
                    Check.Equal("owned", tree.TextOf(parameters[1].Marker!));
                    Check.True(parameters[2].Marker is null, "no marker");
                    Check.Equal("Result<Nothing, StockError>", tree.TextOf(function.ReturnType!));
                    Check.True(!function.IsPublic, "not pub");
                }),
            (
                "Pub async and generic functions",
                "pub fn double(n: Int) -> Int {\n    return n * 2\n}\n\nasync fn main() {\n}\n\nfn largest<T: Ordered, U>(values: List<T>) -> T? {\n    return None\n}\n",
                static tree =>
                {
                    NoDiagnostics(tree);
                    List<FunctionSyntax> functions = [.. new FileSyntax(tree.Root).Functions];
                    Check.True(functions[0].IsPublic, "pub");
                    Check.True(functions[1].IsAsync, "async");
                    Check.True(functions[1].ReturnType is null, "no return type");
                    Check.Equal(2, functions[2].GenericParameters!.ChildNodes().Count());
                    Check.True(new TypeSyntax(functions[2].ReturnType!).MayBeAbsent, "T? may be absent");
                }),
            (
                "Test declaration",
                "test \"doubles\" {\n    assert double(2) == 4\n}\n",
                static tree =>
                {
                    NoDiagnostics(tree);
                    TestSyntax test = new FileSyntax(tree.Root).Tests.Single();
                    Check.Equal("\"doubles\"", tree.TextOf(test.Title));
                    Check.Equal(1, new BlockSyntax(test.Body).Statements.Count());
                }),
            (
                "Use lines",
                "use pricing\nuse package \"Text.Json\"\n\nfn main() {\n    print(pricing.total_cents(2, 3))\n}\n",
                static tree =>
                {
                    NoDiagnostics(tree);
                    Check.Equal(2, new FileSyntax(tree.Root).UseLines.Count());
                }),
            (
                "Use after a declaration is reported",
                "fn main() {\n}\nuse pricing\n",
                static tree =>
                {
                    Check.Equal("AGNI1113", Codes(tree));
                    Check.Equal(1, new FileSyntax(tree.Root).UseLines.Count());
                }),
            (
                "Pub on a test has a machine safe fix",
                "pub test \"x\" {\n}\n",
                static tree =>
                {
                    Check.Equal("AGNI1115", Codes(tree));
                    FixResult fixedText = FixApplier.Apply(tree.File, tree.Diagnostics);
                    Check.Equal("test \"x\" {\n}\n", fixedText.Text);
                }),
            (
                "Statement at top level is not a declaration",
                "let x = 1\nfn main() {\n}\n",
                static tree =>
                {
                    Check.Equal("AGNI1106", Codes(tree));
                    Check.Equal(1, new FileSyntax(tree.Root).Functions.Count());
                    RoundTrips(tree);
                }),
        ];
        FunctionRows.Run(
            parsedSources,
            static row => row.Label,
            static row => row.Verify(Parse(row.Source)),
            cancellationToken);

        return Task.CompletedTask;
    }
}
