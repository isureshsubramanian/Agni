using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class SheetBuilder
{
    private static readonly string CommentStart = new('/', 2);

    public static ContractSheet Build(SyntaxTree tree, Func<SyntaxNode, Verdict>? verdictOf = null, Func<SyntaxNode, int?>? boundOf = null, CheckedFile? checkedFile = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        Func<SyntaxNode, Verdict> verdict = verdictOf ?? (_ => Verdict.Guarded);
        Func<SyntaxNode, int?> bound = boundOf ?? (_ => null);
        var functions = new List<SheetFunction>();
        var foreign = new List<SheetForeign>();
        var used = new List<SyntaxNode>();
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            switch (item.Kind)
            {
                case SyntaxKind.FunctionDeclaration when !new FunctionSyntax(item).IsLemma:
                    functions.Add(Function(tree, item, null, verdict, bound, checkedFile));
                    used.Add(item);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration:
                    string owner = tree.TextOf(item.ChildTokens().First(t => t.Kind == TokenKind.TypeName));
                    IEnumerable<SyntaxNode> members = item.ChildNodes().SelectMany(n => n.ChildNodes());
                    foreach (SyntaxNode member in members.Where(n => n.Kind == SyntaxKind.FunctionDeclaration && !new FunctionSyntax(n).IsLemma))
                    {
                        functions.Add(Function(tree, member, owner, verdict, bound, checkedFile));
                        used.Add(member);
                    }

                    break;
                case SyntaxKind.ForeignDeclaration:
                    var block = new ForeignSyntax(item);
                    string typeName = block.TypeNameText ?? string.Empty;
                    foreach (SyntaxNode binding in block.Bindings)
                    {
                        foreign.Add(Foreign(tree, typeName, binding));
                    }

                    break;
                default:
                    break;
            }
        }

        return new ContractSheet(tree.File.Path, functions, foreign)
        {
            TypeFacts = TypeFacts.Collect(tree, checkedFile, used),
            DeclaredTypeRules = TypeFacts.Declared(tree, checkedFile),
        };
    }

    private static SheetFunction Function(SyntaxTree tree, SyntaxNode node, string? owner, Func<SyntaxNode, Verdict> verdict, Func<SyntaxNode, int?> bound, CheckedFile? checkedFile)
    {
        var function = new FunctionSyntax(node);
        var promises = new List<SheetPromise>();
        foreach (PromiseSyntax promise in function.Promises)
        {
            if (promise.Condition is not { } condition)
            {
                continue;
            }

            string kind = promise.IsRequires ? "requires" : "ensures";
            promises.Add(new SheetPromise(
                kind,
                kind + " " + Formatter.OneLine(tree, condition),
                verdict(promise.Node),
                PlainReading.Condition(tree, condition, checkedFile),
                promise.Node.Span)
            {
                Bound = bound(promise.Node),
                Key = checkedFile is null ? null : Meaning.Key(tree, checkedFile, [condition]),
                Helpers = checkedFile is null ? [] : Meaning.Helpers(tree, checkedFile, [condition]),
            });
        }

        string name = tree.TextOf(function.Name);
        return new SheetFunction(
            owner is null ? name : owner + "." + name,
            Header(tree, node),
            Intent(tree, node),
            promises,
            PlainReading.Function(promises),
            function.Name.Span);
    }

    private static SheetForeign Foreign(SyntaxTree tree, string typeName, SyntaxNode binding)
    {
        string name = typeName + "." + tree.TextOf(new FunctionSyntax(binding).Name);
        return new SheetForeign(
            typeName,
            name,
            Header(tree, binding),
            $"Calls the .NET method {name}. Agni takes what it does on trust: none of it is checked or proved.",
            binding.Span);
    }

    public static string Header(SyntaxTree tree, SyntaxNode function)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(function);
        SyntaxElement[] header = [.. function.Children.TakeWhile(c => c is not SyntaxNode { Kind: SyntaxKind.Promise or SyntaxKind.Block })];
        return Formatter.OneLine(tree, new SyntaxNode(SyntaxKind.FunctionDeclaration, header));
    }

    private static List<string> Intent(SyntaxTree tree, SyntaxNode node)
    {
        int line = tree.File.GetLine(node.Span.Start);
        var lines = new List<string>();
        for (int above = line - 1; above >= 1; above--)
        {
            string text = tree.File.GetLineText(above).Trim();
            if (!text.StartsWith(CommentStart, StringComparison.Ordinal))
            {
                break;
            }

            lines.Insert(0, text);
        }

        return lines;
    }
}
