using System.Security.Cryptography;
using System.Text;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record GapCase(string Text, string Shown);

public static class Gaps
{
    public const int MaxCases = 8;

    public const int MaxParts = 8;

    public const string CaseGapKind = "case-gap";

    public const string FieldGapKind = "field-gap";

    public const string LengthPart = "the length";

    public const string ItemsPart = "the items";

    public static string CaseMessage(string shownCase) => "nothing is promised when " + shownCase;

    public static string PartMessage(string part) => "nothing is promised about " + part + " of the result";

    public static string FieldPart(string field) => "the field " + field;

    public static IReadOnlyList<GapCase> Cases(SpecSource source, string function)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        return ProbeSubject.Find(source, function).Subject is { } subject ? [.. Catalogue(subject).Select(static c => new GapCase(c.Text, c.Shown))] : [];
    }

    public static async Task<IReadOnlyList<SpecFinding>> FindAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        if (ProbeSubject.Find(source, function).Subject is not { } subject || subject.Ensures.Count == 0)
        {
            return [];
        }

        var findings = new List<SpecFinding>();
        foreach (CaseProbe gapCase in Catalogue(subject))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await CaseIsGapAsync(source, subject, function, budget, gapCase, cancellationToken).ConfigureAwait(false))
            {
                findings.Add(Finding(function, CaseGapKind, gapCase.Shown, CaseMessage(gapCase.Shown)));
            }
        }

        bool? promiseCanHold = null;
        foreach (string part in await PartGapsAsync(source, subject, function, budget, cancellationToken).ConfigureAwait(false))
        {
            promiseCanHold ??= await PromiseCanHoldAsync(source, subject, budget, cancellationToken).ConfigureAwait(false);
            if (promiseCanHold != true)
            {
                break;
            }

            findings.Add(Finding(function, FieldGapKind, part, PartMessage(part)));
        }

        return findings;
    }

    private sealed record CaseProbe(string Text, string Shown, IReadOnlyList<ProbeParameter> Values);

    private static List<CaseProbe> Catalogue(ProbeSubject subject)
    {
        SyntaxTree tree = subject.Tree;
        var named = subject.Function.Parameters
            .Where(static p => p.Type.Kind == SyntaxKind.TypeReference)
            .Select(p => (Name: tree.TextOf(p.Name), Type: new TypeSyntax(p.Type)))
            .ToList();
        var cases = new List<CaseProbe>();
        foreach ((string name, TypeSyntax type) in named.Where(p => IsPlain(tree, p.Type, "Int", 0)))
        {
            cases.Add(Plain(name + " == 0"));
        }

        foreach ((string name, TypeSyntax type) in named.Where(p => IsPlain(tree, p.Type, "Int", 0)))
        {
            cases.Add(Plain(name + " < 0"));
        }

        foreach ((string name, TypeSyntax type) in named.Where(p => IsPlain(tree, p.Type, "List", 1) || IsPlain(tree, p.Type, "Text", 0)))
        {
            cases.Add(Plain(name + ".length == 0"));
        }

        foreach ((string name, TypeSyntax type) in named.Where(static p => p.Type.MayBeAbsent))
        {
            cases.Add(Plain(name + " == None"));
        }

        foreach ((string name, TypeSyntax type) in named.Where(static p => !p.Type.MayBeAbsent && !p.Type.Arguments.Any()))
        {
            if (Choice(tree, tree.TextOf(type.Name)) is not { } choiceCases)
            {
                continue;
            }

            foreach ((string caseName, IReadOnlyList<ProbeParameter> fields) in choiceCases)
            {
                if (fields.Count == 0)
                {
                    cases.Add(Plain(name + " == " + caseName));
                    continue;
                }

                ProbeParameter[] values = [.. fields.Select(f => new ProbeParameter(subject.FreshName(f.Name, []), f.Type))];
                string made = caseName + "(" + string.Join(", ", fields.Select((f, i) => f.Name + ": " + values[i].Name)) + ")";
                string shown = caseName + "(" + string.Join(", ", fields.Select(static f => f.Name + ": _")) + ")";
                cases.Add(new CaseProbe(name + " == " + made, name + " == " + shown, values));
            }
        }

        foreach ((string name, TypeSyntax type) in named.Where(p => IsPlain(tree, p.Type, "Result", 2)))
        {
            SyntaxNode failure = type.Arguments.ElementAt(1);
            var value = new ProbeParameter(subject.FreshName("failure", []), Formatter.OneLine(tree, failure));
            cases.Add(new CaseProbe(name + " == Err(" + value.Name + ")", name + " == Err(_)", [value]));
        }

        return [.. cases.Take(MaxCases)];

        static CaseProbe Plain(string text) => new(text, text, []);
    }

    private static bool IsPlain(SyntaxTree tree, TypeSyntax type, string name, int arguments) =>
        !type.MayBeAbsent && type.Arguments.Count() == arguments && string.Equals(tree.TextOf(type.Name), name, StringComparison.Ordinal);

    private static List<(string Name, IReadOnlyList<ProbeParameter> Fields)>? Choice(SyntaxTree tree, string typeName)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items.Where(static i => i.Kind == SyntaxKind.ChoiceDeclaration))
        {
            if (!string.Equals(OwnerName(tree, item), typeName, StringComparison.Ordinal))
            {
                continue;
            }

            if (item.ChildNode(SyntaxKind.GenericParameterList) is not null || item.ChildNode(SyntaxKind.ChoiceBody) is not { } body)
            {
                return null;
            }

            var cases = new List<(string Name, IReadOnlyList<ProbeParameter> Fields)>();
            foreach (SyntaxNode choiceCase in body.ChildNodes().Where(static n => n.Kind == SyntaxKind.ChoiceCase))
            {
                if (choiceCase.ChildTokens().FirstOrDefault() is not { IsMissing: false } caseName)
                {
                    return null;
                }

                ProbeParameter[] fields = choiceCase.ChildNode(SyntaxKind.FieldList) is { } list
                    ? [.. list.ChildNodes().Where(static n => n.Kind == SyntaxKind.Field)
                        .Select(f => new ProbeParameter(tree.TextOf(f.Children[0]), Formatter.OneLine(tree, (SyntaxNode)f.Children[^1])))]
                    : [];
                cases.Add((tree.TextOf(caseName), fields));
            }

            return cases;
        }

        return null;
    }

    private static string OwnerName(SyntaxTree tree, SyntaxNode owner) =>
        owner.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is { } name ? tree.TextOf(name) : string.Empty;

    private static async Task<bool> CaseIsGapAsync(
        SpecSource source,
        ProbeSubject subject,
        string function,
        SpecBudget budget,
        CaseProbe gapCase,
        CancellationToken cancellationToken)
    {
        string[] requires = [.. subject.Requires.Select(static c => c.Text)];
        string[] ensures = [.. subject.Ensures.Select(static c => c.Text)];
        string body = subject.Tree.TextOf(subject.Function.Body);
        string? resultType = subject.ResultTypeText;
        ProbeResult gap;
        if (gapCase.Values.Count == 0)
        {
            gap = await SpecProbes.CaseSaysNothingAsync(source, function, budget, gapCase.Text, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            string withValues = subject.FreshName("agni_gap", []);
            SpecSource copy = WithFunction(source, subject, Function(withValues, [.. subject.Parameters, .. gapCase.Values], resultType, requires, ensures, body));
            gap = await SpecProbes.CaseSaysNothingAsync(copy, withValues, budget, gapCase.Text, cancellationToken).ConfigureAwait(false);
        }

        if (gap.Answer != ProbeAnswer.Holds)
        {
            return false;
        }

        string allowed = subject.FreshName("agni_gap", []);
        SpecSource allowedCopy = WithFunction(
            source,
            subject,
            Function(allowed, [.. subject.Parameters, .. gapCase.Values], resultType, [.. requires, "(" + gapCase.Text + ")"], ensures, body));
        ProbeResult impossible = await SpecProbes.ImpossibleAsync(allowedCopy, allowed, budget, cancellationToken).ConfigureAwait(false);
        return impossible.Answer == ProbeAnswer.DoesNotHold;
    }

    private static async Task<List<string>> PartGapsAsync(SpecSource source, ProbeSubject subject, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        var parts = new List<string>();
        if (subject.ResultTypeText is not { } resultType || subject.ResultType is not { Kind: SyntaxKind.TypeReference } resultNode)
        {
            return parts;
        }

        if (subject.Record(resultType) is { } record)
        {
            foreach (ProbeParameter field in record.Fields.Take(MaxParts))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProbeResult result = await SpecProbes.FieldSaysNothingAsync(source, function, budget, field.Name, cancellationToken).ConfigureAwait(false);
                if (result.Answer == ProbeAnswer.Holds)
                {
                    parts.Add(FieldPart(field.Name));
                }
            }

            return parts;
        }

        if (!IsPlain(subject.Tree, new TypeSyntax(resultNode), "List", 1))
        {
            return parts;
        }

        string valid = subject.FreshName("s", []);
        string item = subject.FreshName("item", []);
        string other = subject.FreshName("other", []);
        if (await ListPartHoldsAsync(
            source,
            subject,
            resultType,
            valid,
            c => "not (forall " + item + " in result: exists " + other + " in " + valid + ": " + other + " == " + item + ") or " + c.Text,
            budget,
            cancellationToken).ConfigureAwait(false))
        {
            parts.Add(LengthPart);
        }

        if (await ListPartHoldsAsync(source, subject, resultType, valid, c => "result.length != " + valid + ".length or " + c.Text, budget, cancellationToken).ConfigureAwait(false))
        {
            parts.Add(ItemsPart);
        }

        return parts;
    }

    private static async Task<bool> ListPartHoldsAsync(
        SpecSource source,
        ProbeSubject subject,
        string resultType,
        string valid,
        Func<ProbeCondition, string> guarded,
        SpecBudget budget,
        CancellationToken cancellationToken)
    {
        string name = subject.FreshName("agni_gap", []);
        string text = Function(
            name,
            [.. subject.Parameters, new ProbeParameter(valid, resultType)],
            resultType,
            [.. subject.Requires.Select(static c => c.Text), .. subject.Ensures.Select(c => c.WithResultAs(valid))],
            [.. subject.Ensures.Select(guarded)],
            "{\n    return " + valid + "\n}");
        ProbeResult result = await SpecProbes.SaysNothingAsync(WithFunction(source, subject, text), name, budget, cancellationToken).ConfigureAwait(false);
        return result.Answer == ProbeAnswer.Holds;
    }

    private static async Task<bool> PromiseCanHoldAsync(SpecSource source, ProbeSubject subject, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (subject.ResultTypeText is not { } resultType)
        {
            return false;
        }

        string valid = subject.FreshName("s", []);
        string name = subject.FreshName("agni_gap", []);
        string text = Function(
            name,
            [.. subject.Parameters, new ProbeParameter(valid, resultType)],
            resultType,
            [.. subject.Requires.Select(static c => c.Text), .. subject.Ensures.Select(c => c.WithResultAs(valid))],
            [],
            "{\n    return " + valid + "\n}");
        ProbeResult result = await SpecProbes.ImpossibleAsync(WithFunction(source, subject, text), name, budget, cancellationToken).ConfigureAwait(false);
        return result.Answer == ProbeAnswer.DoesNotHold;
    }

    private static SpecSource WithFunction(SpecSource source, ProbeSubject subject, string function) =>
        new(source.Path, subject.Text.TrimEnd('\n') + "\n\n" + function) { Check = source.Check };

    private static string Function(
        string name,
        IReadOnlyList<ProbeParameter> parameters,
        string? resultType,
        IReadOnlyList<string> requires,
        IReadOnlyList<string> ensures,
        string body)
    {
        var text = new StringBuilder("fn ").Append(name).Append('(')
            .Append(string.Join(", ", parameters.Select(static p => p.Name + ": " + p.Type))).Append(')');
        if (resultType is not null)
        {
            text.Append(" -> ").Append(resultType);
        }

        foreach (string line in requires)
        {
            text.Append("\n    requires ").Append(line);
        }

        foreach (string line in ensures)
        {
            text.Append("\n    ensures ").Append(line);
        }

        return text.Append('\n').Append(body).Append('\n').ToString();
    }

    private static SpecFinding Finding(string function, string kind, string detail, string message)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(function + "\n" + kind + "\n" + detail));
        return new SpecFinding(function + "-" + kind + "-" + Convert.ToHexStringLower(hash)[..4], function, kind, message, null, []);
    }
}
