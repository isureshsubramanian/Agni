using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal static class Meaning
{
    private const int MaxHelpers = 64;

    public static string Key(SyntaxTree tree, CheckedFile file, IEnumerable<SyntaxNode> nodes, string prefix = "")
    {
        var shape = new StringBuilder(prefix).Append('|');
        foreach (SyntaxNode node in nodes)
        {
            Shape(tree, file, node, shape);
            shape.Append('|');
        }

        return Hash(shape.ToString());
    }

    public static IReadOnlyList<SheetHelper> Helpers(SyntaxTree tree, CheckedFile file, IEnumerable<SyntaxNode> roots)
    {
        var found = new List<SheetHelper>();
        var seen = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        var work = new Queue<SyntaxNode>(roots);
        while (work.Count > 0 && found.Count < MaxHelpers)
        {
            SyntaxNode root = work.Dequeue();
            foreach (SyntaxNode call in root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
            {
                if (file.SymbolOf(call) is not FunctionSymbol { IsBuiltIn: false, Foreign: null, ValueOf: null, Declaration: { } declaration } function
                    || declaration.Kind != SyntaxKind.FunctionDeclaration
                    || !seen.Add(declaration))
                {
                    continue;
                }

                found.Add(new SheetHelper(NameOf(file, function), Key(tree, file, [declaration])));
                work.Enqueue(declaration);
            }
        }

        return found;
    }

    private static string NameOf(CheckedFile file, FunctionSymbol function)
    {
        foreach (DataTypeSymbol data in file.DataTypes)
        {
            foreach (MemberFunction member in data.Members)
            {
                if (ReferenceEquals(member.Function, function))
                {
                    return member.QualifiedName;
                }
            }
        }

        return function.Name;
    }

    private static void Shape(SyntaxTree tree, CheckedFile file, SyntaxNode node, StringBuilder shape)
    {
        shape.Append('(').Append(node.Kind.ToString());
        foreach (SyntaxElement child in node.Children)
        {
            if (child is SyntaxNode inner)
            {
                Shape(tree, file, inner, shape);
                continue;
            }

            var token = (SyntaxToken)child;
            if (token.IsMissing || token.Kind is TokenKind.NewLine or TokenKind.EndOfFile)
            {
                continue;
            }

            shape.Append(' ');
            shape.Append(token.Kind == TokenKind.IntegerLiteral && !token.Token.IsMalformed
                ? "#" + token.Token.IntegerValue.ToString(CultureInfo.InvariantCulture)
                : tree.TextOf(token));
        }

        switch (file.SymbolOf(node))
        {
            case FunctionSymbol { Collection: not CollectionOperation.None } collection when node.Kind == SyntaxKind.CallExpression:
                shape.Append(" @").Append(collection.Collection.ToString());
                break;
            case FunctionSymbol called when node.Kind == SyntaxKind.CallExpression:
                shape.Append(" @").Append(NameOf(file, called));
                break;
            case FieldSymbol field:
                shape.Append(" :").Append(field.Owner.Owner.Name).Append('.').Append(field.Name).Append(':').Append(field.Type.Name);
                break;
            default:
                break;
        }

        shape.Append(')');
    }

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);
}
