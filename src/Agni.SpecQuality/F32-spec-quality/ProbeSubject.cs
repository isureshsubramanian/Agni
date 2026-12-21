using System.Text;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.SpecQuality;

internal sealed record ProbeCondition(SyntaxTree Tree, SyntaxNode Condition, bool IsRequires)
{
    public bool UsesOld => Condition.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.OldExpression);

    public string Text => Spliced(null);

    public string WithResultAs(string name) => Spliced(name);

    private string Spliced(string? resultName)
    {
        string source = Tree.File.Text;
        var text = new StringBuilder("(");
        int at = Condition.Span.Start;
        if (resultName is not null)
        {
            foreach (SyntaxToken token in Condition.DescendantTokens().Where(static t => t.Kind == TokenKind.ResultKeyword && !t.IsMissing))
            {
                text.Append(source, at, token.Span.Start - at).Append(resultName);
                at = token.Span.End;
            }
        }

        text.Append(source, at, Condition.Span.End - at).Append(')');
        return text.ToString();
    }
}

internal sealed record ProbeParameter(string Name, string Type);

internal sealed class ProbeSubject
{
    private const string LineProbe = "agni_probe_text";

    private ProbeSubject(SyntaxTree tree, FunctionSyntax function)
    {
        Tree = tree;
        Function = function;
        Name = tree.TextOf(function.Name);
        Parameters = [.. function.Parameters.Select(p => new ProbeParameter(tree.TextOf(p.Name), Formatter.OneLine(tree, p.Type)))];
        ResultType = function.ReturnType is { } type ? type : null;
        Requires = [.. function.Promises.Where(static p => p.IsRequires && p.Condition is not null).Select(p => new ProbeCondition(tree, p.Condition!, IsRequires: true))];
        Ensures = [.. function.Promises.Where(static p => !p.IsRequires && p.Condition is not null).Select(p => new ProbeCondition(tree, p.Condition!, IsRequires: false))];
        Taken = new HashSet<string>(
            tree.Root.DescendantTokens().Where(static t => t.Kind is TokenKind.Name or TokenKind.TypeName).Select(tree.TextOf),
            StringComparer.Ordinal);
    }

    public SyntaxTree Tree { get; }

    public string Text => Tree.File.Text;

    public FunctionSyntax Function { get; }

    public string Name { get; }

    public IReadOnlyList<ProbeParameter> Parameters { get; }

    public SyntaxNode? ResultType { get; }

    public string? ResultTypeText => ResultType is { } type ? Formatter.OneLine(Tree, type) : null;

    public IReadOnlyList<ProbeCondition> Requires { get; }

    public IReadOnlyList<ProbeCondition> Ensures { get; }

    public HashSet<string> Taken { get; }

    public static (ProbeSubject? Subject, string Reason) Find(SpecSource source, string function)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        SyntaxTree tree = Parser.Parse(new SourceFile(source.Path, source.Text.ReplaceLineEndings("\n")));
        if (tree.Diagnostics.Any(static d => d.Severity == Severity.Error))
        {
            return (null, SpecProbes.FileHasErrors);
        }

        var file = new FileSyntax(tree.Root);
        FunctionSyntax? found = file.Functions.Where(f => string.Equals(tree.TextOf(f.Name), function, StringComparison.Ordinal)).Cast<FunctionSyntax?>().FirstOrDefault();
        if (found is not { } chosen)
        {
            bool member = tree.Root.DescendantNodesAndSelf()
                .Where(static n => n.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration)
                .Any(owner => owner.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.FunctionDeclaration)
                    .Any(n => string.Equals(OwnerName(tree, owner) + "." + tree.TextOf(new FunctionSyntax(n).Name), function, StringComparison.Ordinal)
                        || string.Equals(tree.TextOf(new FunctionSyntax(n).Name), function, StringComparison.Ordinal)));
            return (null, member ? SpecProbes.MemberNotChecked : SpecProbes.NoSuchFunction + function);
        }

        if (chosen.IsLemma || chosen.IsAsync || chosen.IsMutating || chosen.GenericParameters is not null
            || chosen.Parameters.Any(static p => p.Marker is not null))
        {
            return (null, SpecProbes.NotCheckedReason);
        }

        var subject = new ProbeSubject(tree, chosen);
        return subject.Requires.Concat(subject.Ensures).Any(static c => c.UsesOld)
            ? (null, SpecProbes.NotCheckedReason)
            : (subject, string.Empty);
    }

    private static string OwnerName(SyntaxTree tree, SyntaxNode owner) =>
        owner.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } name ? tree.TextOf(name) : string.Empty;

    public string FreshName(string start, IReadOnlyList<ProbeCondition> alsoUsed)
    {
        var used = new HashSet<string>(Taken, StringComparer.Ordinal);
        foreach (ProbeCondition condition in alsoUsed)
        {
            used.UnionWith(condition.Condition.DescendantTokens().Where(static t => t.Kind is TokenKind.Name or TokenKind.TypeName).Select(condition.Tree.TextOf));
        }

        string name = start;
        for (int n = 1; used.Contains(name); n++)
        {
            name = start + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Taken.Add(name);
        return name;
    }

    public string ProbeName(SpecBudget budget)
    {
        string name;
        do
        {
            name = "agni_probe_" + budget.NextProbeNumber().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        while (!Taken.Add(name));

        return name;
    }

    public static (IReadOnlyList<ProbeCondition> Lines, string? Problem) ParseLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<ProbeCondition>();
        foreach (string raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if ((OneLine(line) ?? OneLine("ensures " + line)) is not { } parsed)
            {
                return ([], SpecProbes.LineDoesNotParse + line);
            }

            if (parsed.UsesOld)
            {
                return ([], SpecProbes.NotCheckedReason);
            }

            lines.Add(parsed);
        }

        return lines.Count == 0 ? ([], SpecProbes.LineDoesNotParse + text.Trim()) : (lines, null);
    }

    private static ProbeCondition? OneLine(string line)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile(LineProbe + ".agni", "fn " + LineProbe + "()\n    " + line + "\n{\n}\n"));
        if (tree.Diagnostics.Count > 0 || SyntaxFacts.HasErrors(tree.Root))
        {
            return null;
        }

        SyntaxNode[] items = [.. new FileSyntax(tree.Root).Items];
        if (items is not [{ Kind: SyntaxKind.FunctionDeclaration } only])
        {
            return null;
        }

        var function = new FunctionSyntax(only);
        PromiseSyntax[] promises = [.. function.Promises];
        return promises is [{ Condition: { } condition } promise] && !function.Body.ChildNodes().Any()
            ? new ProbeCondition(tree, condition, promise.IsRequires)
            : null;
    }

    public (string Name, IReadOnlyList<ProbeParameter> Fields)? Record(string typeText)
    {
        if (ResultType is not { Kind: SyntaxKind.TypeReference } reference)
        {
            return null;
        }

        var type = new TypeSyntax(reference);
        if (type.MayBeAbsent || type.Arguments.Any())
        {
            return null;
        }

        foreach (SyntaxNode item in new FileSyntax(Tree.Root).Items.Where(static i => i.Kind == SyntaxKind.RecordDeclaration))
        {
            if (!string.Equals(OwnerName(Tree, item), typeText, StringComparison.Ordinal) || item.ChildNode(SyntaxKind.GenericParameterList) is not null)
            {
                continue;
            }

            SyntaxNode? body = item.ChildNode(SyntaxKind.RecordBody);
            if (body is null)
            {
                return null;
            }

            List<ProbeParameter> fields = [.. body.ChildNodes().Where(static n => n.Kind == SyntaxKind.Field)
                .Select(f => new ProbeParameter(Tree.TextOf(f.Children[0]), Formatter.OneLine(Tree, (SyntaxNode)f.Children[^1])))];
            return (typeText, fields);
        }

        return null;
    }
}
