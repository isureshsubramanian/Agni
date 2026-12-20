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
        var interfaces = new List<SheetInterface>();
        var provided = ProvidedMembers(checkedFile);
        var foreign = new List<SheetForeign>();
        var used = new List<SyntaxNode>();
        var keeperRules = new List<SheetTypeFact>();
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
                        functions.Add(Function(tree, member, owner, verdict, bound, checkedFile) with
                        {
                            KeepsPromisesOf = provided.TryGetValue(member, out string[]? names) ? names : [],
                        });
                        used.Add(member);
                    }

                    break;
                case SyntaxKind.InterfaceDeclaration:
                    var iface = new InterfaceSyntax(item);
                    string name = tree.TextOf(iface.Name);
                    var headers = new List<SheetFunction>();
                    foreach (InterfaceMemberSyntax member in iface.Body.Members)
                    {
                        headers.Add(Entry(tree, member.Node, name, member.Name,
                            Promises(tree, member.Promises, _ => Verdict.Guarded, _ => null, checkedFile)));
                        used.Add(member.Node);
                    }

                    interfaces.Add(new SheetInterface(name,
                        Formatter.OneLine(tree, new SyntaxNode(item.Kind, [.. item.ChildTokens()])), headers));
                    break;
                case SyntaxKind.KeeperDeclaration:
                    KeeperRules(tree, new KeeperSyntax(item), checkedFile, keeperRules);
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
            Interfaces = interfaces,
            TypeFacts = TypeFacts.Collect(tree, checkedFile, used),
            DeclaredTypeRules = TypeFacts.Declared(tree, checkedFile),
            KeeperRules = keeperRules,
        };
    }

    private static void KeeperRules(SyntaxTree tree, KeeperSyntax keeper, CheckedFile? checkedFile, List<SheetTypeFact> rules)
    {
        if (keeper.Name is not { IsMissing: false } name)
        {
            return;
        }

        string owner = tree.TextOf(name);
        foreach (SyntaxNode invariant in keeper.Invariants)
        {
            if (invariant.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind)) is not { } condition)
            {
                continue;
            }

            rules.Add(new SheetTypeFact(owner, "invariant " + Formatter.OneLine(tree, condition),
                PlainReading.Condition(tree, condition, checkedFile), invariant.Span)
            {
                Key = checkedFile is null ? null : Meaning.Key(tree, checkedFile, [condition], owner),
                Helpers = checkedFile is null ? [] : Meaning.Helpers(tree, checkedFile, [condition]),
            });
        }
    }

    private static SheetFunction Function(SyntaxTree tree, SyntaxNode node, string? owner, Func<SyntaxNode, Verdict> verdict, Func<SyntaxNode, int?> bound, CheckedFile? checkedFile)
    {
        var function = new FunctionSyntax(node);
        return Entry(tree, node, owner, function.Name, Promises(tree, function.Promises, verdict, bound, checkedFile));
    }

    private static Dictionary<SyntaxNode, string[]> ProvidedMembers(CheckedFile? file) =>
        (file?.DataTypes ?? []).SelectMany(data => data.Conformances)
            .SelectMany(conformance => conformance.Members)
            .GroupBy<ProvidedMember, SyntaxNode>(member => member.Implementation.Declaration, ReferenceEqualityComparer.Instance)
            .ToDictionary(group => group.Key, group => group.Select(member => member.Interface.Name + "." + member.Member.Name).ToArray());

    private static List<SheetPromise> Promises(SyntaxTree tree, IEnumerable<PromiseSyntax> lines, Func<SyntaxNode, Verdict> verdict, Func<SyntaxNode, int?> bound, CheckedFile? checkedFile)
    {
        var promises = new List<SheetPromise>();
        foreach (PromiseSyntax promise in lines)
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

        return promises;
    }

    private static SheetFunction Entry(SyntaxTree tree, SyntaxNode node, string? owner, SyntaxToken nameToken, IReadOnlyList<SheetPromise> promises)
    {
        string name = tree.TextOf(nameToken);
        return new SheetFunction(
            owner is null ? name : owner + "." + name,
            Header(tree, node),
            Intent(tree, node),
            promises,
            PlainReading.Function(promises),
            nameToken.Span);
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
