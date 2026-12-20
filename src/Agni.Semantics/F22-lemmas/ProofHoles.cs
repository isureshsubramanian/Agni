using System.Text.RegularExpressions;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record HoleView(TextSpan Span, string Owner, IReadOnlyList<string> Goal, IReadOnlyList<string> Known)
{
    public string Message =>
        "Proof hole in " + Owner + ". Still to prove here: "
        + (Goal.Count == 0 ? "nothing is promised at this point (no 'ensures' line)" : string.Join("; ", Goal))
        + ". Known here: " + (Known.Count == 0 ? "nothing yet" : string.Join("; ", Known)) + ".";
}

public static partial class ProofCode
{
    public const string ProofFileEnding = ".proof.agni";

    public static bool IsLemma(FunctionSymbol function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return function.Declaration is { Kind: SyntaxKind.FunctionDeclaration } declaration && new FunctionSyntax(declaration).IsLemma;
    }

    public static bool IsProofFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(ProofFileEnding, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<HoleView> Holes(CheckedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Holes(file.Tree, file.SymbolOf);
    }

    public static IReadOnlyList<HoleView> Holes(SyntaxTree tree, Func<SyntaxNode, Symbol?> symbolOf)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(symbolOf);
        var holes = new List<HoleView>();
        foreach (SyntaxNode item in tree.Root.ChildNodes())
        {
            if (item.Kind is not (SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration))
            {
                continue;
            }

            foreach (SyntaxNode hole in item.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.HoleStatement && IsWellFormedHole(n)))
            {
                holes.Add(Describe(tree, symbolOf, item, hole));
            }
        }

        return holes;
    }

    internal static bool IsWellFormedHole(SyntaxNode hole) =>
        hole.ChildTokens().Count(static t => t.Kind == TokenKind.Question && !t.IsMissing) == 2 && hole.Children.Count == 2;

    private static HoleView Describe(SyntaxTree tree, Func<SyntaxNode, Symbol?> symbolOf, SyntaxNode item, SyntaxNode hole)
    {
        var known = new List<string>();
        var goal = new List<string>();
        string owner;
        if (item.Kind == SyntaxKind.FunctionDeclaration)
        {
            var function = new FunctionSyntax(item);
            owner = (function.IsLemma ? "lemma '" : "function '") + tree.TextOf(function.Name) + "'";
            known.AddRange(ParameterRules(tree, symbolOf, function));
            foreach (PromiseSyntax promise in function.Promises.Where(static p => p.Condition is not null))
            {
                (promise.IsRequires ? known : goal).Add(Formatter.OneLine(tree, promise.Condition!));
            }
        }
        else
        {
            owner = "a test";
        }

        List<SyntaxNode> path = PathTo(item, hole);
        for (int i = 0; i + 1 < path.Count; i++)
        {
            SyntaxNode node = path[i];
            SyntaxNode next = path[i + 1];
            switch (node.Kind)
            {
                case SyntaxKind.Block:
                    foreach (SyntaxNode earlier in node.ChildNodes().TakeWhile(n => !ReferenceEquals(n, next)))
                    {
                        known.AddRange(FactsOf(tree, symbolOf, earlier));
                    }

                    break;
                case SyntaxKind.IfExpression:
                    known.AddRange(BranchFacts(tree, node, next));
                    break;
                case SyntaxKind.WhileStatement when next.Kind == SyntaxKind.Block:
                    if (node.ChildNodes().FirstOrDefault(n => TreeReader.IsExpression(n.Kind)) is { } loopCondition)
                    {
                        known.Add(Formatter.OneLine(tree, loopCondition));
                    }

                    known.AddRange(LoopPromiseSyntax.Of(node).Where(static p => p.IsInvariant && p.Condition is not null).Select(p => Formatter.OneLine(tree, p.Condition!)));
                    break;
                case SyntaxKind.ForStatement when next.Kind == SyntaxKind.Block:
                    known.AddRange(LoopPromiseSyntax.Of(node).Where(static p => p.IsInvariant && p.Condition is not null).Select(p => Formatter.OneLine(tree, p.Condition!)));
                    break;
                case SyntaxKind.MatchArm:
                    if (node.ChildNode(SyntaxKind.Pattern) is { } pattern)
                    {
                        known.Add("the value matched is " + Formatter.OneLine(tree, pattern));
                    }

                    break;
                default:
                    break;
            }
        }

        return new HoleView(hole.Span, owner, goal, known);
    }

    private static IEnumerable<string> ParameterRules(SyntaxTree tree, Func<SyntaxNode, Symbol?> symbolOf, FunctionSyntax function)
    {
        IReadOnlyList<ParameterSymbol> symbols = symbolOf(function.Node) is FunctionSymbol known ? known.Parameters : [];
        int index = 0;
        foreach (ParameterSyntax parameter in function.Parameters)
        {
            Symbol? symbol = symbolOf(parameter.Node) ?? (index < symbols.Count ? symbols[index] : null);
            index++;
            if (symbol?.Type.Range is { } range)
            {
                yield return tree.TextOf(parameter.Name) + " is a " + range.Name + " (" + range.RuleText + ")";
            }
        }
    }

    private static List<SyntaxNode> PathTo(SyntaxNode root, SyntaxNode target)
    {
        var path = new List<SyntaxNode> { root };
        SyntaxNode current = root;
        while (!ReferenceEquals(current, target))
        {
            SyntaxNode? inside = current.ChildNodes().FirstOrDefault(n => ReferenceEquals(n, target)
                || (n.Span.Start <= target.Span.Start && target.Span.End <= n.Span.End && n.DescendantNodesAndSelf().Any(d => ReferenceEquals(d, target))));
            if (inside is null)
            {
                break;
            }

            path.Add(inside);
            current = inside;
        }

        return path;
    }

    private static List<string> BranchFacts(SyntaxTree tree, SyntaxNode ifExpression, SyntaxNode next)
    {
        var conditions = new List<string>();
        SyntaxNode? first = ifExpression.ChildNodes().FirstOrDefault(n => TreeReader.IsExpression(n.Kind));
        if (first is not null)
        {
            conditions.Add(Formatter.OneLine(tree, first));
        }

        if (next.Kind == SyntaxKind.Block)
        {
            return conditions;
        }

        var facts = new List<string>();
        foreach (SyntaxNode clause in ifExpression.ChildNodes().Where(static n => n.Kind is SyntaxKind.ElseIfClause or SyntaxKind.ElseClause))
        {
            if (ReferenceEquals(clause, next))
            {
                facts.AddRange(conditions.Select(static c => "not (" + c + ")"));
                if (clause.Kind == SyntaxKind.ElseIfClause && clause.ChildNodes().FirstOrDefault(n => TreeReader.IsExpression(n.Kind)) is { } own)
                {
                    facts.Add(Formatter.OneLine(tree, own));
                }

                return facts;
            }

            if (clause.ChildNodes().FirstOrDefault(n => TreeReader.IsExpression(n.Kind)) is { } condition)
            {
                conditions.Add(Formatter.OneLine(tree, condition));
            }
        }

        return facts;
    }

    private static IEnumerable<string> FactsOf(SyntaxTree tree, Func<SyntaxNode, Symbol?> symbolOf, SyntaxNode statement)
    {
        switch (statement.Kind)
        {
            case SyntaxKind.LetStatement when TreeReader.NameToken(statement) is { IsMissing: false } name && TreeReader.FirstExpression(statement) is { } value:
                return [tree.TextOf(name) + " == " + Formatter.OneLine(tree, value)];
            case SyntaxKind.AssertStatement when TreeReader.FirstExpression(statement) is { } condition:
                return [Formatter.OneLine(tree, condition)];
            case SyntaxKind.CalcStatement when CalcConclusion(tree, statement) is { } conclusion:
                return [conclusion];
            case SyntaxKind.ExpressionStatement when TreeReader.FirstExpression(statement) is { } expression
                && TreeReader.Unwrap(expression) is { Kind: SyntaxKind.CallExpression } call
                && symbolOf(call) is FunctionSymbol callee && IsLemma(callee):
                return LemmaFacts(tree, call, callee);
            default:
                return [];
        }
    }

    internal static string? CalcConclusion(SyntaxTree tree, SyntaxNode calc)
    {
        SyntaxNode[] terms = [.. calc.ChildNodes().Where(n => TreeReader.IsExpression(n.Kind))];
        SyntaxToken[] operators = [.. calc.ChildTokens().Where(static t => IsCalcOperator(t.Kind))];
        if (terms.Length < 2 || operators.Length != terms.Length - 1)
        {
            return null;
        }

        return Formatter.OneLine(tree, terms[0]) + " " + TokenFacts.FixedText(Strongest(operators.Select(static o => o.Kind))) + " " + Formatter.OneLine(tree, terms[^1]);
    }

    internal static bool IsCalcOperator(TokenKind kind) =>
        kind is TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual;

    public static TokenKind Strongest(IEnumerable<TokenKind> operators)
    {
        ArgumentNullException.ThrowIfNull(operators);
        TokenKind[] all = [.. operators];
        if (all.Contains(TokenKind.Less))
        {
            return TokenKind.Less;
        }

        if (all.Contains(TokenKind.Greater))
        {
            return TokenKind.Greater;
        }

        if (all.Contains(TokenKind.LessEqual))
        {
            return TokenKind.LessEqual;
        }

        return all.Contains(TokenKind.GreaterEqual) ? TokenKind.GreaterEqual : TokenKind.EqualEqual;
    }

    private static IEnumerable<string> LemmaFacts(SyntaxTree tree, SyntaxNode call, FunctionSymbol lemma)
    {
        SyntaxNode[] arguments = [.. (call.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes() ?? []).Where(static n => n.Kind == SyntaxKind.Argument)
            .Select(static a => TreeReader.FirstExpression(a)).OfType<SyntaxNode>()];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < lemma.Parameters.Count && i < arguments.Length; i++)
        {
            string text = Formatter.OneLine(tree, arguments[i]);
            map[lemma.Parameters[i].Name] = TreeReader.IsSimpleOperand(TreeReader.Unwrap(arguments[i])) ? text : "(" + text + ")";
        }

        string from = " (from " + Formatter.OneLine(tree, call) + ")";
        foreach (PromiseSyntax promise in new FunctionSyntax(lemma.Declaration!).Promises.Where(static p => !p.IsRequires && p.Condition is not null))
        {
            string text = Formatter.OneLine(tree, promise.Condition!);
            foreach ((string name, string value) in map)
            {
                text = Regex.Replace(text, @"(?<![\w.])" + Regex.Escape(name) + @"(?!\w)", value.Replace("$", "$$", StringComparison.Ordinal), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }

            yield return text + from;
        }
    }
}
