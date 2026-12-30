using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class AssistReview
{
    public static (ContractSheet Comparison, IReadOnlyList<AssistReviewItem> Pending) Collect(
        SyntaxTree before, CheckedFile checkedFile, ContractSheet sheet, Baseline? baseline)
    {
        SyntaxTree after = checkedFile.Tree;
        var previous = Functions(before).Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        previous.UnionWith((baseline?.Functions ?? []).Select(static f => f.Name));
        var pending = new List<AssistReviewItem>();
        var newFunctions = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, SyntaxNode node) in Functions(after))
        {
            if (previous.Contains(name))
            {
                continue;
            }

            newFunctions.Add(name);
            pending.AddRange(node.DescendantNodesAndSelf()
                .Where(static n => n.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise)
                .Select(n => new AssistReviewItem(name, Formatter.OneLine(after, n))));
        }

        var previousTypes = TypeDeclarations(before).Select(static item => item.Name).ToHashSet(StringComparer.Ordinal);
        var newRecords = TypeDeclarations(after)
            .Where(item => item.Node.Kind == SyntaxKind.RecordDeclaration && !previousTypes.Contains(item.Name))
            .Select(static item => item.Name).ToHashSet(StringComparer.Ordinal);
        previousTypes.UnionWith((baseline?.DeclaredTypeRules ?? []).Select(static t => t.Name));
        previousTypes.UnionWith((baseline?.TypeFacts ?? []).Select(static t => t.Name));
        var newRules = sheet.DeclaredTypeRules.Where(rule => !previousTypes.Contains(rule.Name))
            .ToDictionary(static rule => rule.Name, StringComparer.Ordinal);
        pending.AddRange(newRules.Values.Select(static rule => new AssistReviewItem(rule.Name, rule.Text)));

        var newRanges = new HashSet<RangeTypeSymbol>(ReferenceEqualityComparer.Instance);
        newRanges.UnionWith(checkedFile.RangeTypes.Where(range => newRules.ContainsKey(range.Name)));
        var newFields = checkedFile.DataTypes.Where(record => newRecords.Contains(record.Name))
            .SelectMany(static record => record.Cases).SelectMany(static item => item.Fields)
            .Where(field => field.Type.Range is { } range && newRanges.Contains(range))
            .Select(static field => (field.Owner.Owner.Name + "." + field.Name, field.NameSpan))
            .ToHashSet();
        var approvedFacts = (baseline?.TypeFacts ?? []).Select(static fact => fact.Name).ToHashSet(StringComparer.Ordinal);

        ContractSheet comparison = sheet with
        {
            Functions = [.. sheet.Functions.Select(f => newFunctions.Contains(f.Name)
                ? f with { Promises = [.. f.Promises.Where(static p => p.InheritedFrom is not null)] }
                : f)],
            DeclaredTypeRules = [.. sheet.DeclaredTypeRules.Where(rule => !newRules.ContainsKey(rule.Name))],
            TypeFacts = [.. sheet.TypeFacts.Where(fact => approvedFacts.Contains(fact.Name)
                || (!newFields.Contains((fact.Name, fact.Span))
                    && (!newRules.TryGetValue(fact.Name, out SheetTypeFact? direct) || fact.Span != direct.Span)))],
        };
        return (comparison, pending);
    }

    private static IEnumerable<(string Name, SyntaxNode Node)> TypeDeclarations(SyntaxTree tree)
    {
        foreach (SyntaxNode node in tree.Root.ChildNodes())
        {
            SyntaxToken? name = node.Kind == SyntaxKind.TypeDeclaration ? new RangeTypeSyntax(node).Name
                : node.ChildTokens().FirstOrDefault(static token => token.Kind == TokenKind.TypeName && !token.IsMissing);
            if (name is { IsMissing: false })
            {
                yield return (tree.TextOf(name), node);
            }
        }
    }

    public static string BaselineWithPending(string? previous, IReadOnlyList<AssistReviewItem> pending)
    {
        const string EmptyBaseline = """{"sheetVersion":1,"functions":[],"foreign":[],"assumptionCount":0}""";
        JsonNode root = JsonNode.Parse(previous ?? EmptyBaseline)!;
        root[AssistReviewItem.Field] = JsonSerializer.SerializeToNode(pending.Select(static item =>
            new { declaration = item.Declaration, promise = item.Promise }));
        return ApprovalSeal.Apply(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", add: previous is null);
    }

    private static IEnumerable<(string Name, SyntaxNode Node)> Functions(SyntaxTree tree)
    {
        foreach (SyntaxNode item in tree.Root.ChildNodes())
        {
            if (item.Kind == SyntaxKind.FunctionDeclaration)
            {
                yield return (tree.TextOf(new FunctionSyntax(item).Name), item);
            }
            else if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration
                && item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } owner)
            {
                foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes()))
                    .Where(static n => n.Kind == SyntaxKind.FunctionDeclaration))
                {
                    yield return (tree.TextOf(owner) + "." + tree.TextOf(new FunctionSyntax(member).Name), member);
                }
            }
        }
    }
}
