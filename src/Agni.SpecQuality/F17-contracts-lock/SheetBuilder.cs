using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class SheetBuilder
{
    private static readonly string CommentStart = new('/', 2);

    public static ContractSheet Build(SyntaxTree tree, Func<SyntaxNode, Verdict>? verdictOf = null, Func<SyntaxNode, int?>? boundOf = null, CheckedFile? checkedFile = null,
        CheckedProgram? program = null)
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
                    functions.Add(Function(tree, item, null, verdict, bound, checkedFile, program));
                    used.Add(item);
                    break;
                case SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration:
                    string owner = tree.TextOf(item.ChildTokens().First(t => t.Kind == TokenKind.TypeName));
                    IEnumerable<SyntaxNode> members = item.ChildNodes().SelectMany(n => n.ChildNodes());
                    foreach (SyntaxNode member in members.Where(n => n.Kind == SyntaxKind.FunctionDeclaration && !new FunctionSyntax(n).IsLemma))
                    {
                        ProvidedMember[] providers = provided.GetValueOrDefault(member) ?? [];
                        functions.Add(Function(tree, member, owner, verdict, bound, checkedFile, program) with
                        {
                            KeepsPromisesOf = [.. providers.Select(p => p.Interface.Name + "." + p.Member.Name)],
                            ProviderPromises = [.. providers.SelectMany(p => ProviderPromises(p, checkedFile!, program))],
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
                            Promises(tree, member.Promises, _ => Verdict.Guarded, _ => null, checkedFile, program), iface.IsPublic));
                        used.Add(member.Node);
                    }

                    interfaces.Add(new SheetInterface(name,
                        Formatter.OneLine(tree, new SyntaxNode(item.Kind, [.. item.ChildTokens()])), headers));
                    break;
                case SyntaxKind.KeeperDeclaration:
                    var keeper = new KeeperSyntax(item);
                    KeeperRules(tree, keeper, checkedFile, keeperRules, program);
                    if (keeper.Name is { IsMissing: false } keeperName)
                    {
                        string keeperOwner = tree.TextOf(keeperName);
                        foreach (FunctionSyntax member in keeper.Functions.Where(static f => !f.IsLemma))
                        {
                            functions.Add(Function(tree, member.Node, keeperOwner, verdict, bound, checkedFile, program));
                            used.Add(member.Node);
                        }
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

        SyntaxToken? target = tree.Root.ChildNode(SyntaxKind.RefinesLine)?.ChildTokens()
            .FirstOrDefault(token => !token.IsMissing && token.Kind is TokenKind.Name or TokenKind.TypeName);
        return new ContractSheet(tree.File.Path, functions, foreign)
        {
            Interfaces = interfaces,
            Refinement = target is null ? null : new SheetRefinement(tree.TextOf(target), target.Span),
            TypeFacts = TypeFacts.Collect(tree, checkedFile, used, program),
            DeclaredTypeRules = TypeFacts.Declared(tree, checkedFile, program),
            KeeperRules = keeperRules,
            JsonNames = JsonNameSheet.Collect(checkedFile, program),
            DatabaseCommands = checkedFile is null ? [] : DatabaseSheet.Commands(checkedFile),
            TableLines = TableLineSheet.Lines(checkedFile),
            StaticLines = StaticLineSheet.Lines(checkedFile),
        };
    }

    private static void KeeperRules(SyntaxTree tree, KeeperSyntax keeper, CheckedFile? checkedFile, List<SheetTypeFact> rules, CheckedProgram? program)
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
                Helpers = checkedFile is null ? [] : Meaning.Helpers(tree, checkedFile, [condition], program),
            });
        }
    }

    private static SheetFunction Function(SyntaxTree tree, SyntaxNode node, string? owner, Func<SyntaxNode, Verdict> verdict, Func<SyntaxNode, int?> bound, CheckedFile? checkedFile, CheckedProgram? program)
    {
        var function = new FunctionSyntax(node);
        var promises = new List<SheetPromise>();
        FunctionSymbol? symbol = owner is null ? checkedFile?.Functions.FirstOrDefault(f => ReferenceEquals(f.Declaration, node)) : null;
        foreach (InheritedPromise inherited in symbol?.InheritedPromises ?? [])
        {
            if (inherited.SimpleModule is not { ModuleName: { } module } simple)
            {
                continue;
            }

            string origin = " (from " + module + ")";
            promises.AddRange(Promises(simple.Tree, [new PromiseSyntax(inherited.Line)], _ => Verdict.Guarded, _ => null, simple, program)
                .Select(promise => promise with
                {
                    Text = promise.Text + origin,
                    Reading = promise.Reading + origin,
                    Span = function.Name.Span,
                    InheritedFrom = module,
                }));
        }

        promises.AddRange(Promises(tree, function.Promises, verdict, bound, checkedFile, program));
        return Entry(tree, node, owner, function.Name, promises);
    }

    private static Dictionary<SyntaxNode, ProvidedMember[]> ProvidedMembers(CheckedFile? file) =>
        (file?.DataTypes ?? []).SelectMany(data => data.Conformances)
            .SelectMany(conformance => conformance.Members)
            .GroupBy<ProvidedMember, SyntaxNode>(member => member.Implementation.Declaration, ReferenceEqualityComparer.Instance)
            .ToDictionary(group => group.Key, group => group.ToArray());

    private static IEnumerable<SheetPromise> ProviderPromises(ProvidedMember provider, CheckedFile file, CheckedProgram? program)
    {
        SyntaxNode declaration = provider.Member.Declaration!;
        CheckedFile declaring = program?.FileOf(declaration) ?? file;
        if (program is null && !file.Tree.Root.DescendantNodesAndSelf().Contains(declaration))
        {
            return [];
        }

        string label = provider.Interface.Name;
        string origin = ReferenceEquals(declaring, file) ? label : declaring.ModuleName + "." + label;
        string suffix = " (from " + label + ")";
        return Promises(declaring.Tree, new InterfaceMemberSyntax(declaration).Promises, _ => Verdict.Guarded, _ => null, declaring, program)
            .Select(promise => promise with
            {
                Text = promise.Text + suffix,
                Reading = promise.Reading + suffix,
                Span = provider.Implementation.Function.NameSpan,
                InheritedFrom = origin,
                FromInterface = true,
            });
    }

    private static List<SheetPromise> Promises(SyntaxTree tree, IEnumerable<PromiseSyntax> lines, Func<SyntaxNode, Verdict> verdict, Func<SyntaxNode, int?> bound, CheckedFile? checkedFile, CheckedProgram? program)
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
                DisplayText = !promise.IsRequires && condition.Kind == SyntaxKind.MatchExpression
                    ? Formatter.MultilinePromiseText(tree, promise) : null,
                Bound = bound(promise.Node),
                Key = checkedFile is null ? null : Meaning.Key(tree, checkedFile, [condition], program: program),
                Helpers = checkedFile is null ? [] : Meaning.Helpers(tree, checkedFile, [condition], program),
            });
        }

        return promises;
    }

    private static SheetFunction Entry(SyntaxTree tree, SyntaxNode node, string? owner, SyntaxToken nameToken, IReadOnlyList<SheetPromise> promises, bool publicInterfaceMember = false)
    {
        string name = tree.TextOf(nameToken);
        string reading = PlainReading.Function(promises);
        if (node.ChildNode(SyntaxKind.ReturnType)?.ChildNode(SyntaxKind.TypeReference) is { } type
            && new TypeSyntax(type) is { MayBeAbsent: false } returned
            && tree.TextOf(returned.Name) == "Seq")
        {
            reading += " It gives the items one at a time.";
        }

        List<string> intent = Intent(tree, node);
        return new SheetFunction(
            owner is null ? name : owner + "." + name,
            Header(tree, node),
            intent,
            promises,
            reading,
            nameToken.Span)
        {
            ApprovalIntent = publicInterfaceMember || node.Kind == SyntaxKind.FunctionDeclaration && (new FunctionSyntax(node).IsPublic || RouteLineSyntax.Of(node) is not null)
                ? string.Join(' ', intent.SelectMany(static line => line[CommentStart.Length..]
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
                : null,
        };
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
