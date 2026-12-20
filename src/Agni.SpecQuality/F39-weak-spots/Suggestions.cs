using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class Suggestions
{
    public const string Fallback = "no stronger promise found; consider confirming examples with 'agni contracts --examples'";

    public const string ImpossibleKind = "impossible-requires";

    public const string SaysNothingKind = "says-nothing";

    public const string WrongVersionKind = "wrong-version";

    public const string ConflictAdvice = "check these lines, which can never all be true together: ";

    public const string RangeRuleNote = "; together with the range rule of ";

    public const string ConflictNotFound = "check the conflicting requires lines and parameter range rules";

    public const string EnsuresPrefix = "ensures ";

    private static readonly string[] ArithmeticOperators = ["+", "-", "*", "/", "%"];

    public static async Task<SpecFinding> SuggestAsync(SpecSource source, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(finding);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        switch (finding.Kind)
        {
            case ImpossibleKind:
                IReadOnlyList<string>? lines = await SmallestConflictAsync(source, finding.Function, budget, cancellationToken).ConfigureAwait(false);
                return finding with { Suggestion = lines is null ? ConflictNotFound : ConflictText(source, finding.Function, lines) };
            case SaysNothingKind or WrongVersionKind or Gaps.CaseGapKind or Gaps.FieldGapKind:
                string? line = await StrongerAsync(source, finding, budget, cancellationToken).ConfigureAwait(false);
                return finding with { Suggestion = line is null ? Fallback : EnsuresPrefix + line };
            default:
                return finding;
        }
    }

    public static async Task<IReadOnlyList<string>?> SmallestConflictAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        if (ProbeSubject.Find(source, function).Subject is not { } subject || subject.Requires.Count == 0)
        {
            return null;
        }

        List<int> kept = [.. Enumerable.Range(0, subject.Requires.Count)];
        if (!await ConflictsAsync(source, subject, kept, budget, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        foreach (int line in Enumerable.Range(0, subject.Requires.Count))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (kept.Count == 1)
            {
                break;
            }

            List<int> trial = [.. kept.Where(k => k != line)];
            if (await ConflictsAsync(source, subject, trial, budget, cancellationToken).ConfigureAwait(false))
            {
                kept = trial;
            }
        }

        return [.. kept.Select(k => Formatter.OneLine(subject.Tree, subject.Requires[k].Condition))];
    }

    public static IReadOnlyList<string> Candidates(SpecSource source, string function)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        return ProbeSubject.Find(source, function).Subject is { } subject ? Templates(subject) : [];
    }

    private static string ConflictText(SpecSource source, string function, IReadOnlyList<string> lines)
    {
        var text = new StringBuilder(ConflictAdvice).Append(string.Join("; ", lines.Select(static l => "requires " + l)));
        if (ProbeSubject.Find(source, function).Subject is { } subject)
        {
            HashSet<string> ranged = RangeTypeNames(subject.Tree);
            string[] used = [.. lines.SelectMany(NameTokens)];
            foreach (ProbeParameter parameter in subject.Parameters.Where(p => ranged.Contains(p.Type) && used.Contains(p.Name, StringComparer.Ordinal)))
            {
                text.Append(RangeRuleNote).Append(parameter.Name).Append(": ").Append(parameter.Type);
            }
        }

        return text.ToString();
    }

    private static IEnumerable<string> NameTokens(string line)
    {
        var name = new StringBuilder();
        foreach (char c in line + " ")
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                name.Append(c);
                continue;
            }

            if (name.Length > 0)
            {
                yield return name.ToString();
                name.Clear();
            }
        }
    }

    private static HashSet<string> RangeTypeNames(SyntaxTree tree) =>
        new(
            new FileSyntax(tree.Root).Items
                .Where(static i => i.Kind == SyntaxKind.TypeDeclaration)
                .Select(i => i.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is { } name ? tree.TextOf(name) : string.Empty)
                .Where(static n => n.Length > 0),
            StringComparer.Ordinal);

    private static async Task<bool> ConflictsAsync(SpecSource source, ProbeSubject subject, IReadOnlyList<int> lines, SpecBudget budget, CancellationToken cancellationToken)
    {
        string name = subject.FreshName("agni_conflict", []);
        string text = Function(
            name,
            subject.Parameters,
            subject.ResultTypeText,
            [.. lines.Select(k => subject.Requires[k].Text)],
            [],
            subject.Tree.TextOf(subject.Function.Body));
        ProbeResult result = await SpecProbes.ImpossibleAsync(Appended(source, subject.Text, text), name, budget, cancellationToken).ConfigureAwait(false);
        return result.Answer == ProbeAnswer.Holds;
    }

    private static async Task<string?> StrongerAsync(SpecSource source, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (ProbeSubject.Find(source, finding.Function).Subject is not { } subject || subject.ResultTypeText is null)
        {
            return null;
        }

        Func<string, Task<bool>>? rulesOut = finding.Kind switch
        {
            SaysNothingKind => line => ClosesSaysNothingAsync(source, subject, finding.Function, line, budget, cancellationToken),
            WrongVersionKind => WrongVersionCheck(source, subject, finding, budget, cancellationToken),
            Gaps.CaseGapKind => CaseCheck(source, subject, finding, budget, cancellationToken),
            Gaps.FieldGapKind => PartCheck(source, subject, finding, budget, cancellationToken),
            _ => null,
        };
        if (rulesOut is null)
        {
            return null;
        }

        List<string> candidates = [.. Templates(subject)];
        GapCase? gapCase = finding.Kind == Gaps.CaseGapKind ? MatchingCase(source, finding) : null;
        bool caseTried = false;
        for (int i = 0; ; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (budget.IsExhausted)
            {
                return null;
            }

            if (i == candidates.Count)
            {
                if (caseTried || gapCase is null || !string.Equals(gapCase.Text, gapCase.Shown, StringComparison.Ordinal))
                {
                    return null;
                }

                caseTried = true;
                if (await CaseValueAsync(source, subject, finding.Function, gapCase.Text, budget, cancellationToken).ConfigureAwait(false) is not { } value)
                {
                    return null;
                }

                string caseLine = "not (" + gapCase.Text + ") or result == " + value;
                if (candidates.Contains(caseLine, StringComparer.Ordinal))
                {
                    return null;
                }

                candidates.Add(caseLine);
            }

            string candidate = candidates[i];
            ProbeResult holds = await SpecProbes.CandidateHoldsAsync(source, finding.Function, budget, candidate, cancellationToken).ConfigureAwait(false);
            if (holds.Answer == ProbeAnswer.Holds
                && await rulesOut(candidate).ConfigureAwait(false)
                && WithCandidate(subject, candidate) is { } text
                && await SpecProbes.AllProvedWithCandidateAsync(Copy(source, text), CandidateStart(subject), budget, cancellationToken).ConfigureAwait(false))
            {
                return candidate;
            }
        }
    }

    private static List<string> Templates(ProbeSubject subject)
    {
        var lines = new List<string>();
        if (subject.ResultTypeText is not { } resultType)
        {
            return lines;
        }

        SyntaxTree tree = subject.Tree;
        SyntaxNode[] statements = [.. subject.Function.Body.ChildNodes()];
        if (statements is [{ Kind: SyntaxKind.ReturnStatement } returned]
            && returned.ChildNodes().FirstOrDefault(static n => SyntaxFacts.IsExpression(n.Kind)) is { } expression)
        {
            string text = Formatter.OneLine(tree, expression);
            lines.Add("result == " + (NeedsParentheses(tree, expression) ? "(" + text + ")" : text));
        }

        ProbeParameter[] sameType = [.. subject.Parameters.Where(p => string.Equals(p.Type, resultType, StringComparison.Ordinal))];
        foreach (ProbeParameter parameter in sameType)
        {
            lines.Add("result == " + parameter.Name);
            lines.Add("result <= " + parameter.Name);
            lines.Add("result >= " + parameter.Name);
        }

        bool resultIsList = IsNamed(resultType, "List<");
        bool resultHasLength = resultIsList || string.Equals(resultType, "Text", StringComparison.Ordinal);
        ProbeParameter[] lists = [.. subject.Parameters.Where(static p => IsNamed(p.Type, "List<"))];
        if (resultHasLength)
        {
            foreach (ProbeParameter parameter in subject.Parameters.Where(static p => IsNamed(p.Type, "List<") || string.Equals(p.Type, "Text", StringComparison.Ordinal)))
            {
                lines.Add("result.length == " + parameter.Name + ".length");
            }
        }

        foreach (ProbeParameter parameter in lists.Where(p => string.Equals(p.Type, "List<" + resultType + ">", StringComparison.Ordinal)))
        {
            lines.Add(parameter.Name + ".contains(result)");
        }

        if (resultIsList)
        {
            foreach (ProbeParameter parameter in sameType.Where(static p => IsNamed(p.Type, "List<")))
            {
                lines.Add("same_items(result, " + parameter.Name + ")");
            }

            lines.Add("is_sorted(result)");
        }

        return [.. lines.Distinct(StringComparer.Ordinal)];
    }

    private static bool IsNamed(string type, string start) => type.StartsWith(start, StringComparison.Ordinal) && type.EndsWith('>');

    private static bool NeedsParentheses(SyntaxTree tree, SyntaxNode expression)
    {
        if (expression.Kind is SyntaxKind.LiteralExpression or SyntaxKind.NameExpression or SyntaxKind.CallExpression
            or SyntaxKind.FieldAccessExpression or SyntaxKind.IndexExpression or SyntaxKind.ParenthesizedExpression
            or SyntaxKind.TextExpression or SyntaxKind.ListExpression)
        {
            return false;
        }

        return expression.Kind != SyntaxKind.BinaryExpression
            || expression.ChildTokens().FirstOrDefault() is not { } operatorToken
            || !ArithmeticOperators.Contains(tree.TextOf(operatorToken), StringComparer.Ordinal);
    }

    private const string CandidateIndent = "\n    ";

    private static int CandidateStart(ProbeSubject subject) => subject.Function.Promises.Last().Node.Span.End + CandidateIndent.Length;

    private static string? WithCandidate(ProbeSubject subject, string line)
    {
        PromiseSyntax[] promises = [.. subject.Function.Promises];
        string text = subject.Text;
        if (promises.Length == 0)
        {
            return null;
        }

        int at = promises[^1].Node.Span.End;
        return text[..at] + CandidateIndent + EnsuresPrefix + line + text[at..];
    }

    private static SpecSource Copy(SpecSource source, string text) => source with { Text = text };

    private static SpecSource Appended(SpecSource source, string text, string function) =>
        Copy(source, text.TrimEnd('\n') + "\n\n" + function);

    private static async Task<bool> ClosesSaysNothingAsync(SpecSource source, ProbeSubject subject, string function, string line, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (WithCandidate(subject, line) is not { } text)
        {
            return false;
        }

        ProbeResult result = await SpecProbes.SaysNothingAsync(Copy(source, text), function, budget, cancellationToken).ConfigureAwait(false);
        return result.Answer == ProbeAnswer.DoesNotHold;
    }

    private static Func<string, Task<bool>>? WrongVersionCheck(SpecSource source, ProbeSubject subject, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        string? wrongResult = null;
        var pins = new List<string>();
        foreach ((string name, string value) in finding.Inputs)
        {
            if (string.Equals(name, SpecProbes.ResultInputName, StringComparison.Ordinal))
            {
                wrongResult = value;
            }
        }

        foreach (ProbeParameter parameter in subject.Parameters)
        {
            if (finding.Inputs.Where(i => string.Equals(i.Name, parameter.Name, StringComparison.Ordinal)).Select(static i => i.Value).FirstOrDefault() is not { } value)
            {
                return null;
            }

            pins.Add("(" + parameter.Name + " == " + value + ")");
        }

        if (wrongResult is null)
        {
            return null;
        }

        string wrongName = subject.FreshName("agni_wrong", []);
        string wrong = Function(
            wrongName,
            subject.Parameters,
            subject.ResultTypeText,
            [.. subject.Requires.Select(static c => c.Text), .. pins],
            [],
            "{\n    return " + wrongResult + "\n}");
        SpecSource copy = Appended(source, subject.Text, wrong);
        return async line =>
        {
            ProbeResult result = await SpecProbes.CandidateHoldsAsync(copy, wrongName, budget, line, cancellationToken).ConfigureAwait(false);
            return result.Answer == ProbeAnswer.DoesNotHold;
        };
    }

    private static GapCase? MatchingCase(SpecSource source, SpecFinding finding) =>
        Gaps.Cases(source, finding.Function)
            .Where(c => finding.Message.Contains(Gaps.CaseMessage(c.Shown), StringComparison.Ordinal))
            .OrderByDescending(static c => c.Shown.Length)
            .FirstOrDefault();

    private static Func<string, Task<bool>>? CaseCheck(SpecSource source, ProbeSubject subject, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (MatchingCase(source, finding) is not { } gapCase)
        {
            return null;
        }

        string function = finding.Function;
        if (string.Equals(gapCase.Text, gapCase.Shown, StringComparison.Ordinal))
        {
            return async line =>
            {
                if (WithCandidate(subject, line) is not { } text)
                {
                    return false;
                }

                ProbeResult result = await SpecProbes.CaseSaysNothingAsync(Copy(source, text), function, budget, gapCase.Text, cancellationToken).ConfigureAwait(false);
                return result.Answer == ProbeAnswer.DoesNotHold;
            };
        }

        if (CaseValues(subject, gapCase) is not { } values)
        {
            return null;
        }

        return async line =>
        {
            if (WithCandidate(subject, line) is not { } text || ProbeSubject.Find(Copy(source, text), function).Subject is not { } stronger)
            {
                return false;
            }

            string name = stronger.FreshName("agni_case", []);
            string wrapper = Function(
                name,
                [.. stronger.Parameters, .. values],
                stronger.ResultTypeText,
                [.. stronger.Requires.Select(static c => c.Text)],
                [.. stronger.Ensures.Select(static c => c.Text)],
                stronger.Tree.TextOf(stronger.Function.Body));
            ProbeResult result = await SpecProbes.CaseSaysNothingAsync(Appended(source, text, wrapper), name, budget, gapCase.Text, cancellationToken).ConfigureAwait(false);
            return result.Answer == ProbeAnswer.DoesNotHold;
        };
    }

    private static List<ProbeParameter>? CaseValues(ProbeSubject subject, GapCase gapCase)
    {
        int equals = gapCase.Text.IndexOf(" == ", StringComparison.Ordinal);
        int open = gapCase.Text.IndexOf('(', StringComparison.Ordinal);
        if (equals < 0 || open < equals || !gapCase.Text.EndsWith(')'))
        {
            return null;
        }

        string parameterName = gapCase.Text[..equals];
        string caseName = gapCase.Text[(equals + 4)..open];
        string[] items = gapCase.Text[(open + 1)..^1].Split(", ");
        if (subject.Function.Parameters.Where(p => string.Equals(subject.Tree.TextOf(p.Name), parameterName, StringComparison.Ordinal)).Select(static p => p.Type).FirstOrDefault() is not { Kind: SyntaxKind.TypeReference } typeNode)
        {
            return null;
        }

        var type = new TypeSyntax(typeNode);
        if (string.Equals(caseName, "Err", StringComparison.Ordinal))
        {
            return items is [{ } only] && type.Arguments.Count() == 2
                ? [new ProbeParameter(only, Formatter.OneLine(subject.Tree, type.Arguments.ElementAt(1)))]
                : null;
        }

        if (ChoiceFields(subject.Tree, subject.Tree.TextOf(type.Name), caseName) is not { } fields)
        {
            return null;
        }

        var values = new List<ProbeParameter>();
        foreach (string item in items)
        {
            int colon = item.IndexOf(": ", StringComparison.Ordinal);
            if (colon < 0 || fields.FirstOrDefault(f => string.Equals(f.Name, item[..colon], StringComparison.Ordinal)) is not { } field)
            {
                return null;
            }

            values.Add(new ProbeParameter(item[(colon + 2)..], field.Type));
        }

        return values;
    }

    private static List<ProbeParameter>? ChoiceFields(SyntaxTree tree, string typeName, string caseName)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items.Where(static i => i.Kind == SyntaxKind.ChoiceDeclaration))
        {
            if (item.ChildTokens().FirstOrDefault(static t => t.Kind == TokenKind.TypeName) is not { } name
                || !string.Equals(tree.TextOf(name), typeName, StringComparison.Ordinal)
                || item.ChildNode(SyntaxKind.ChoiceBody) is not { } body)
            {
                continue;
            }

            foreach (SyntaxNode choiceCase in body.ChildNodes().Where(static n => n.Kind == SyntaxKind.ChoiceCase))
            {
                if (choiceCase.ChildTokens().FirstOrDefault() is { IsMissing: false } caseToken
                    && string.Equals(tree.TextOf(caseToken), caseName, StringComparison.Ordinal))
                {
                    return choiceCase.ChildNode(SyntaxKind.FieldList) is { } list
                        ? [.. list.ChildNodes().Where(static n => n.Kind == SyntaxKind.Field)
                            .Select(f => new ProbeParameter(tree.TextOf(f.Children[0]), Formatter.OneLine(tree, (SyntaxNode)f.Children[^1])))]
                        : [];
                }
            }
        }

        return null;
    }

    private static Func<string, Task<bool>>? PartCheck(SpecSource source, ProbeSubject subject, SpecFinding finding, SpecBudget budget, CancellationToken cancellationToken)
    {
        string function = finding.Function;
        if (subject.ResultTypeText is not { } resultType)
        {
            return null;
        }

        if (subject.Record(resultType) is { } record)
        {
            if (record.Fields.FirstOrDefault(f => finding.Message.Contains(Gaps.PartMessage(Gaps.FieldPart(f.Name)), StringComparison.Ordinal)) is not { } field)
            {
                return null;
            }

            return async line =>
            {
                if (WithCandidate(subject, line) is not { } text)
                {
                    return false;
                }

                ProbeResult result = await SpecProbes.FieldSaysNothingAsync(Copy(source, text), function, budget, field.Name, cancellationToken).ConfigureAwait(false);
                return result.Answer == ProbeAnswer.DoesNotHold;
            };
        }

        bool length = finding.Message.Contains(Gaps.PartMessage(Gaps.LengthPart), StringComparison.Ordinal);
        bool items = finding.Message.Contains(Gaps.PartMessage(Gaps.ItemsPart), StringComparison.Ordinal);
        if (length == items || !IsNamed(resultType, "List<"))
        {
            return null;
        }

        return async line =>
        {
            if (WithCandidate(subject, line) is not { } text || ProbeSubject.Find(Copy(source, text), function).Subject is not { } stronger)
            {
                return false;
            }

            string valid = stronger.FreshName("s", []);
            string item = stronger.FreshName("item", []);
            string other = stronger.FreshName("other", []);
            Func<ProbeCondition, string> guarded = length
                ? c => "not (forall " + item + " in result: exists " + other + " in " + valid + ": " + other + " == " + item + ") or " + c.Text
                : c => "result.length != " + valid + ".length or " + c.Text;
            string name = stronger.FreshName("agni_part", []);
            string wrapper = Function(
                name,
                [.. stronger.Parameters, new ProbeParameter(valid, resultType)],
                resultType,
                [.. stronger.Requires.Select(static c => c.Text), .. stronger.Ensures.Select(c => c.WithResultAs(valid))],
                [.. stronger.Ensures.Select(guarded)],
                "{\n    return " + valid + "\n}");
            ProbeResult result = await SpecProbes.SaysNothingAsync(Appended(source, text, wrapper), name, budget, cancellationToken).ConfigureAwait(false);
            return result.Answer == ProbeAnswer.DoesNotHold;
        };
    }

    private static async Task<string?> CaseValueAsync(SpecSource source, ProbeSubject subject, string function, string caseText, SpecBudget budget, CancellationToken cancellationToken)
    {
        string witness = subject.FreshName("agni_witness", []);
        string text = Function(
            witness,
            subject.Parameters,
            subject.ResultTypeText,
            [.. subject.Requires.Select(static c => c.Text), "(" + caseText + ")"],
            [],
            subject.Tree.TextOf(subject.Function.Body));
        ProbeResult found = await SpecProbes.ImpossibleAsync(Appended(source, subject.Text, text), witness, budget, cancellationToken).ConfigureAwait(false);
        if (found.Answer != ProbeAnswer.DoesNotHold)
        {
            return null;
        }

        var arguments = new List<string>();
        foreach (ProbeParameter parameter in subject.Parameters)
        {
            if (found.Inputs.Where(i => string.Equals(i.Name, parameter.Name, StringComparison.Ordinal)).Select(static i => i.Value).FirstOrDefault() is not { } value)
            {
                return null;
            }

            arguments.Add(value);
        }

        string runner = subject.FreshName("agni_value", []);
        string call = Function(runner, [], subject.ResultTypeText, [], [], "{\n    return " + function + "(" + string.Join(", ", arguments) + ")\n}");
        string copy = subject.Text.TrimEnd('\n') + "\n\n" + call;
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, copy)), cancellationToken).ConfigureAwait(false);
        SpecCheck check = await SpecCopies.CheckAsync(source, tree, cancellationToken).ConfigureAwait(false);
        if (check.FirstError is not null)
        {
            return null;
        }

        CoreProgram program = await DeepWork.RunAsync(check.Lower, cancellationToken).ConfigureAwait(false);
        string runnerName = SpecCopies.CoreName(program, runner);
        if (program.FindFunction(SpecCopies.CoreName(program, function)) is not { } real || program.FindFunction(runnerName) is null)
        {
            return null;
        }

        CoreRunResult run = await CoreInterpreter
            .CallAsync(program, runnerName, [], TextWriter.Null, new CoreRunLimits { StepBudget = GeneratedTestOptions.DefaultStepBudget }, cancellationToken)
            .ConfigureAwait(false);
        return run.Outcome == CoreRunOutcome.Finished ? ExampleCases.Source(run.Value, real.ReturnType, program) : null;
    }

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
}
