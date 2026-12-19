using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.ParserKit;

namespace Agni.Tests.Functions;

internal static class ParserItemTests
{
    [Test]
    private static async Task Function_with_markers_and_return_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn add_stock(mut inventory: Inventory, owned item: Text, amount: Int) -> Result<Nothing, StockError> {\n    return Ok()\n}\n");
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
    }

    [Test]
    private static async Task Pub_async_and_generic_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("pub fn double(n: Int) -> Int {\n    return n * 2\n}\n\nasync fn main() {\n}\n\nfn largest<T: Ordered, U>(values: List<T>) -> T? {\n    return None\n}\n");
        NoDiagnostics(tree);
        List<FunctionSyntax> functions = [.. new FileSyntax(tree.Root).Functions];
        Check.True(functions[0].IsPublic, "pub");
        Check.True(functions[1].IsAsync, "async");
        Check.True(functions[1].ReturnType is null, "no return type");
        Check.Equal(2, functions[2].GenericParameters!.ChildNodes().Count());
        Check.True(new TypeSyntax(functions[2].ReturnType!).MayBeAbsent, "T? may be absent");
    }

    [Test]
    private static async Task Test_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("test \"doubles\" {\n    assert double(2) == 4\n}\n");
        NoDiagnostics(tree);
        TestSyntax test = new FileSyntax(tree.Root).Tests.Single();
        Check.Equal("\"doubles\"", tree.TextOf(test.Title));
        Check.Equal(1, new BlockSyntax(test.Body).Statements.Count());
    }

    [Test]
    private static async Task Use_lines(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("use pricing\nuse package \"Text.Json\"\n\nfn main() {\n    print(pricing.total_cents(2, 3))\n}\n");
        NoDiagnostics(tree);
        Check.Equal(2, new FileSyntax(tree.Root).UseLines.Count());
    }

    [Test]
    private static async Task Use_after_a_declaration_is_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("fn main() {\n}\nuse pricing\n");
        Check.Equal("AGNI1113", Codes(tree));
        Check.Equal(1, new FileSyntax(tree.Root).UseLines.Count());
    }

    [Test]
    private static async Task Pub_on_a_test_has_a_machine_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("pub test \"x\" {\n}\n");
        Check.Equal("AGNI1115", Codes(tree));
        FixResult fixedText = FixApplier.Apply(tree.File, tree.Diagnostics);
        Check.Equal("test \"x\" {\n}\n", fixedText.Text);
    }

    [Test]
    private static async Task Statement_at_top_level_is_not_a_declaration(CancellationToken cancellationToken)
    {
        await Task.Yield();
        SyntaxTree tree = Parse("let x = 1\nfn main() {\n}\n");
        Check.Equal("AGNI1106", Codes(tree));
        Check.Equal(1, new FileSyntax(tree.Root).Functions.Count());
        RoundTrips(tree);
    }
}
