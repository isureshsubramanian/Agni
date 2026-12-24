using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal static class Meaning
{
    private const int MaxHelpers = 64;

    public static string Key(SyntaxTree tree, CheckedFile? file, IEnumerable<SyntaxNode> nodes, string prefix = "", CheckedProgram? program = null)
    {
        var shape = new StringBuilder(prefix).Append('|');
        foreach (SyntaxNode node in nodes)
        {
            CheckedFile? owner = program?.FileOf(node);
            Shape(owner?.Tree ?? tree, owner ?? file, node, shape, program);
            shape.Append('|');
        }

        return Hash(shape.ToString());
    }

    public static IReadOnlyList<SheetHelper> Helpers(SyntaxTree tree, CheckedFile file, IEnumerable<SyntaxNode> roots, CheckedProgram? program = null)
    {
        var found = new List<SheetHelper>();
        var seen = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);
        var work = new Queue<SyntaxNode>(roots);
        var throughRules = new Queue<SyntaxNode>();
        while (work.Count + throughRules.Count > 0 && found.Count < MaxHelpers)
        {
            bool throughRule = work.Count == 0;
            Queue<SyntaxNode> next = throughRule ? throughRules : work;
            SyntaxNode root = next.Dequeue();
            CheckedFile calling = program?.FileOf(root) ?? file;
            foreach (SyntaxNode call in root.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.CallExpression))
            {
                IReadOnlyList<RangeTypeSymbol> used = calling.RangeConversions.TryGetValue(call, out RangeTypeSymbol? converted) ? [converted]
                    : calling.SymbolOf(call) is FunctionSymbol called ? TypeFacts.RulesIn(called) : [];
                foreach (RangeTypeSymbol range in used)
                {
                    if (!seen.Add(range.Rule)
                        || program?.FileOf(range.Rule) is not { ModuleName: { } module } typeFile || ReferenceEquals(typeFile, file))
                    {
                        continue;
                    }

                    SyntaxNode[] rules = [.. range.Chain.Select(static c => c.Rule)];
                    found.Add(new SheetHelper(PackageContractModule.WithoutMark(module) + "." + range.Name,
                        Key(typeFile.Tree, typeFile, rules, range.Name + ":" + range.Base.Name, program)) { IsTypeRule = true });
                    foreach (SyntaxNode rule in rules)
                    {
                        throughRules.Enqueue(rule);
                    }
                }

                if (calling.SymbolOf(call) is not FunctionSymbol { IsBuiltIn: false, Foreign: null, ValueOf: null, Declaration: { } declaration } function
                    || declaration.Kind != SyntaxKind.FunctionDeclaration
                    || !seen.Add(declaration))
                {
                    continue;
                }

                CheckedFile declaring = program?.FileOf(declaration) ?? file;
                string name = NameOf(declaring, function);
                if (!ReferenceEquals(declaring, file))
                {
                    name = declaring.ModuleName + "." + name;
                }

                found.Add(new SheetHelper(name, Key(declaring.Tree, declaring, [declaration], program: program)) { IsTypeRule = throughRule });
                next.Enqueue(declaration);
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

    private static void Shape(SyntaxTree tree, CheckedFile? file, SyntaxNode node, StringBuilder shape, CheckedProgram? program)
    {
        shape.Append('(').Append(node.Kind.ToString());
        foreach (SyntaxElement child in node.Children)
        {
            if (child is SyntaxNode inner)
            {
                Shape(tree, file, inner, shape, program);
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

        switch (file?.SymbolOf(node))
        {
            case FunctionSymbol { Collection: not CollectionOperation.None } collection when node.Kind == SyntaxKind.CallExpression:
                shape.Append(" @").Append(collection.Collection.ToString());
                break;
            case FunctionSymbol called when node.Kind == SyntaxKind.CallExpression:
                CheckedFile declaring = called.Declaration is { } declaration ? program?.FileOf(declaration) ?? file : file;
                shape.Append(" @");
                if (declaring != file)
                {
                    shape.Append(declaring.ModuleName).Append('.');
                }

                shape.Append(NameOf(declaring!, called));
                break;
            case FieldSymbol field:
                shape.Append(" :").Append(field.Owner.Owner.Name).Append('.').Append(field.Name).Append(':').Append(field.Type.Name);
                break;
            default:
                break;
        }

        shape.Append(')');
    }

    internal static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 8);
}
