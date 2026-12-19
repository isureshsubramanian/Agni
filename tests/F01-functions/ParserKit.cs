using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class ParserKit
{
    public static readonly string[] SampleNames = ["fizz", "shapes", "lookup", "inventory", "clamp", "sum"];

    public static SyntaxTree Parse(string text) => Parser.Parse(new SourceFile("test.agni", text));

    public static SyntaxTree ParseBody(string statements) => Parse("fn main() {\n" + statements + "\n}\n");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F01-functions", "Samples", $"parser-model-c-{name}.agni"), cancellationToken);

    public static string Codes(SyntaxTree tree) => string.Join(",", tree.Diagnostics.Select(d => d.Code));

    public static void NoDiagnostics(SyntaxTree tree) =>
        Check.True(tree.Diagnostics.Count == 0, "expected no diagnostics but got:\n" + DiagnosticText.Format(tree.Diagnostics));

    public static void RoundTrips(SyntaxTree tree) => Check.Equal(tree.File.Text, tree.Rebuild(), "rebuilt text");

    public static SyntaxNode Body(SyntaxTree tree) => new FunctionSyntax(new FileSyntax(tree.Root).Functions.First().Node).Body;

    public static List<SyntaxNode> Statements(SyntaxTree tree) => [.. new BlockSyntax(Body(tree)).Statements];

    public static SyntaxTree ParseValue(string expression, out SyntaxNode value)
    {
        SyntaxTree tree = ParseBody("let x = " + expression);
        value = new BindingSyntax(Statements(tree)[0]).Value;
        return tree;
    }

    public static string ValueShape(string expression)
    {
        SyntaxTree tree = ParseValue(expression, out SyntaxNode value);
        NoDiagnostics(tree);
        return Shape(tree, value);
    }

    public static string Shape(SyntaxTree tree, SyntaxElement element)
    {
        var text = new StringBuilder();
        Append(tree, element, text);
        return text.ToString();
    }

    private static void Append(SyntaxTree tree, SyntaxElement element, StringBuilder text)
    {
        if (element is SyntaxNode { Kind: SyntaxKind.BinaryExpression } binary)
        {
            var view = new BinarySyntax(binary);
            text.Append('(');
            Append(tree, view.Left, text);
            text.Append(' ').Append(tree.TextOf(view.Operator)).Append(' ');
            Append(tree, view.Right, text);
            text.Append(')');
        }
        else if (element is SyntaxNode { Kind: SyntaxKind.UnaryExpression } unary)
        {
            var view = new UnarySyntax(unary);
            text.Append('(').Append(tree.TextOf(view.Operator)).Append(' ');
            Append(tree, view.Operand, text);
            text.Append(')');
        }
        else if (element is SyntaxNode { Kind: SyntaxKind.TryExpression } attempt)
        {
            text.Append('(');
            Append(tree, attempt.Children[0], text);
            text.Append(")?");
        }
        else
        {
            text.Append(tree.TextOf(element));
        }
    }
}
