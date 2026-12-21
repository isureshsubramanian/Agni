using System.Security.Cryptography;
using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public sealed record SecondOpinionRecord(
    string PromiseFingerprint,
    string ModelA,
    string ModelB,
    string Outcome,
    IReadOnlyList<(string Name, string Value)> Inputs)
{
    public const string Agree = "agree";

    public const string Differ = "differ";

    public const string NoUsablePromise = "no-usable-promise";

    public const string NotChecked = "not-checked";

    public string Function { get; init; } = string.Empty;

    public string Reason { get; init; } = string.Empty;

    public IReadOnlyList<string> AnswerA { get; init; } = [];

    public IReadOnlyList<string> AnswerB { get; init; } = [];

    public IReadOnlyList<SecondOpinionComparison> Comparisons { get; init; } = [];

    public IReadOnlyList<SpecFinding> Findings { get; init; } = [];
}

public sealed record SecondOpinionComparison(
    string First,
    string Second,
    ProbeAnswer Answer,
    IReadOnlyList<(string Name, string Value)> Inputs,
    string Reason);

public sealed record SecondOpinionQuestion(string Function, string Header, string Intent, IReadOnlyList<string> TypeRules);

public sealed record SecondOpinionAnswer(string Model, IReadOnlyList<string> Lines, string? Problem)
{
    public bool IsUsable => Problem is null;
}

public static class SecondOpinion
{
    public const string Purpose = "second-opinion";

    public const string FindingKind = "second-opinion";

    public const string NoUsablePromiseMessage = "the model gave no usable promise";

    public const string NoIntentLine = "the function has no intent line";

    public const string FilePromiseLabel = "the file's promise";

    public const string HeaderLabel = "header: ";

    public const string IntentLabel = "intent: ";

    public const string TypeRuleLabel = "type rule: ";

    public const string PreviousAnswerLabel = "your previous answer: ";

    public const string ErrorLabel = "error: ";

    public const string ReplyChangesFile = "the reply changes more of the file than the promise lines";

    public const string DifferSuggestion =
        "try the input shown with both promises, decide which one says what the function should do, then reword the promise or the intent line";

    public const string NoUsableSuggestion =
        "run the second opinion again, or check the model program named in AGNI_MODEL_A or AGNI_MODEL_B";

    private static readonly string CommentStart = new('/', 2);

    public static IReadOnlyList<string> FunctionsWithIntent(SpecSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SyntaxTree tree = Parse(source.Text, source.Path);
        var names = new List<string>();
        foreach ((string name, SyntaxNode node) in Declared(tree))
        {
            if (IntentOf(tree, node).Length > 0)
            {
                names.Add(name);
            }
        }

        return names;
    }

    public static string? PromiseFingerprint(SpecSource source, string function)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        SyntaxTree tree = Parse(source.Text, source.Path);
        if (Find(tree, function) is not { } node)
        {
            return null;
        }

        var shape = new StringBuilder(function).Append('\n').Append(SheetBuilder.Header(tree, node));
        foreach (PromiseSyntax promise in new FunctionSyntax(node).Promises)
        {
            if (promise.Condition is { } condition)
            {
                shape.Append('\n').Append(promise.IsRequires ? "requires " : "ensures ").Append(Formatter.OneLine(tree, condition));
            }
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(shape.ToString())))[..16];
    }

    public static async Task<(SecondOpinionQuestion? Question, string Reason)> QuestionAsync(SpecSource source, string function, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        (ProbeSubject? subject, string reason) = ProbeSubject.Find(source, function);
        if (subject is null)
        {
            return (null, reason);
        }

        SyntaxTree tree = subject.Tree;
        SyntaxNode node = subject.Function.Node;
        string intent = IntentOf(tree, node);
        if (intent.Length == 0)
        {
            return (null, NoIntentLine);
        }

        CheckedProgram? program = await CheckProgramAsync(source, tree, cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = program?.EntryFile ?? await CheckAsync(source, tree, cancellationToken).ConfigureAwait(false);
        if (program?.HasErrors == true || FirstError(tree, checkedFile) is not null)
        {
            return (null, SpecProbes.FileHasErrors);
        }

        SyntaxTree checkedTree = checkedFile.Tree;
        SyntaxNode checkedNode = Find(checkedTree, function) ?? node;
        string[] rules = [.. TypeFacts.Collect(checkedTree, checkedFile, [checkedNode], program).Select(static f => f.Name + ": " + f.Text)];
        return (new SecondOpinionQuestion(function, SheetBuilder.Header(tree, node), intent, rules), string.Empty);
    }

    public static IReadOnlyList<string> RequestTexts(SecondOpinionQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return [HeaderLabel + question.Header, IntentLabel + question.Intent, .. question.TypeRules.Select(static r => TypeRuleLabel + r)];
    }

    public static IReadOnlyList<string> RetryTexts(SecondOpinionQuestion question, string previousReply, string error)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(previousReply);
        ArgumentNullException.ThrowIfNull(error);
        return [.. RequestTexts(question), PreviousAnswerLabel + previousReply.Trim(), ErrorLabel + error];
    }

    public static async Task<SecondOpinionAnswer> CheckAnswerAsync(SpecSource source, string function, string model, string reply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(reply);
        string text = source.Text.ReplaceLineEndings("\n");
        SyntaxTree tree = Parse(text, source.Path);
        if (Find(tree, function) is not { } node)
        {
            return new SecondOpinionAnswer(model, [], SpecProbes.NoSuchFunction + function);
        }

        string[] replyLines = [.. reply.ReplaceLineEndings("\n").Split('\n').Select(static l => l.Trim()).Where(static l => l.Length > 0)];
        if (replyLines.Length == 0)
        {
            return new SecondOpinionAnswer(model, [], SpecProbes.LineDoesNotParse + reply.Trim());
        }

        SyntaxElement[] header = [.. node.Children.TakeWhile(static c => c is not SyntaxNode { Kind: SyntaxKind.Promise or SyntaxKind.Block })];
        int headerEnd = header[^1].Span.End;
        int bodyStart = new FunctionSyntax(node).Body.Span.Start;
        var copy = new StringBuilder(text, 0, headerEnd, text.Length + reply.Length + 64);
        foreach (string line in replyLines)
        {
            bool clause = line.StartsWith("requires ", StringComparison.Ordinal) || line.StartsWith("ensures ", StringComparison.Ordinal);
            copy.Append('\n').Append(clause ? "    " : "        ").Append(line);
        }

        copy.Append('\n').Append(text, bodyStart, text.Length - bodyStart);
        SyntaxTree copyTree = Parse(copy.ToString(), source.Path);
        if (copyTree.Diagnostics.FirstOrDefault(static d => d.Severity == Severity.Error) is { } parseError)
        {
            return new SecondOpinionAnswer(model, [], parseError.Code + " " + parseError.Message);
        }

        if (new FileSyntax(copyTree.Root).Items.Count() != new FileSyntax(tree.Root).Items.Count() || Find(copyTree, function) is not { } copied)
        {
            return new SecondOpinionAnswer(model, [], ReplyChangesFile);
        }

        PromiseSyntax[] promises = [.. new FunctionSyntax(copied).Promises];
        if (promises.Length == 0 || promises.Any(static p => p.Condition is null))
        {
            return new SecondOpinionAnswer(model, [], SpecProbes.LineDoesNotParse + reply.Trim());
        }

        CheckedProgram? copyProgram = await CheckProgramAsync(source, copyTree, cancellationToken).ConfigureAwait(false);
        CheckedFile checkedCopy = copyProgram?.EntryFile ?? await CheckAsync(source, copyTree, cancellationToken).ConfigureAwait(false);
        Diagnostic? error = copyProgram?.AllDiagnostics.FirstOrDefault(static d => d.Severity == Severity.Error) ?? FirstError(copyTree, checkedCopy);
        if (error is not null)
        {
            return new SecondOpinionAnswer(model, [], error.Code + " " + error.Message);
        }

        string[] lines = [.. promises.Select(p => (p.IsRequires ? "requires " : "ensures ") + Formatter.OneLine(copyTree, p.Condition!))];
        return new SecondOpinionAnswer(model, lines, null);
    }

    public static async Task<SecondOpinionRecord> CompareAsync(
        SpecSource source,
        string function,
        SpecBudget budget,
        SecondOpinionAnswer answerA,
        SecondOpinionAnswer answerB,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(answerA);
        ArgumentNullException.ThrowIfNull(answerB);
        string fingerprint = PromiseFingerprint(source, function) ?? string.Empty;
        string labelA = "model A (" + answerA.Model + ")";
        string labelB = "model B (" + answerB.Model + ")";
        string? filePromise = FileEnsures(source, function);
        var findings = new List<SpecFinding>();
        foreach ((SecondOpinionAnswer answer, string label) in new[] { (answerA, labelA), (answerB, labelB) })
        {
            if (!answer.IsUsable)
            {
                findings.Add(new SpecFinding(
                    FindingId(function, label + "\n" + NoUsablePromiseMessage),
                    function,
                    FindingKind,
                    $"{function}: {label}: {NoUsablePromiseMessage}.",
                    NoUsableSuggestion,
                    []));
            }
        }

        var comparisons = new List<SecondOpinionComparison>();
        if (answerA.IsUsable && answerB.IsUsable)
        {
            comparisons.Add(await CompareOneAsync(source, function, budget, labelA, Ensures(answerA.Lines), labelB, Ensures(answerB.Lines), cancellationToken).ConfigureAwait(false));
        }

        foreach ((SecondOpinionAnswer answer, string label) in new[] { (answerA, labelA), (answerB, labelB) })
        {
            if (answer.IsUsable)
            {
                comparisons.Add(await CompareOneAsync(source, function, budget, label, Ensures(answer.Lines), FilePromiseLabel, filePromise, cancellationToken).ConfigureAwait(false));
            }
        }

        foreach (SecondOpinionComparison differing in comparisons.Where(static c => c.Answer == ProbeAnswer.DoesNotHold))
        {
            string inputs = string.Join(", ", differing.Inputs.Select(static i => i.Name + " = " + i.Value));
            findings.Add(new SpecFinding(
                FindingId(function, differing.First + "\n" + differing.Second + "\n" + inputs),
                function,
                FindingKind,
                $"{function}: {differing.First} and {differing.Second} disagree" + (inputs.Length == 0 ? "." : $" for {inputs}."),
                DifferSuggestion,
                differing.Inputs));
        }

        (string outcome, IReadOnlyList<(string Name, string Value)> outcomeInputs, string reason) =
            comparisons.FirstOrDefault(static c => c.Answer == ProbeAnswer.DoesNotHold) is { } first
                ? (SecondOpinionRecord.Differ, first.Inputs, string.Empty)
                : !answerA.IsUsable || !answerB.IsUsable
                    ? (SecondOpinionRecord.NoUsablePromise, (IReadOnlyList<(string Name, string Value)>)[], NoUsablePromiseMessage)
                    : comparisons.FirstOrDefault(static c => c.Answer != ProbeAnswer.Holds) is { } open
                        ? (SecondOpinionRecord.NotChecked, [], open.Reason)
                        : (SecondOpinionRecord.Agree, [], string.Empty);
        return new SecondOpinionRecord(fingerprint, answerA.Model, answerB.Model, outcome, outcomeInputs)
        {
            Function = function,
            Reason = reason,
            AnswerA = answerA.Lines,
            AnswerB = answerB.Lines,
            Comparisons = comparisons,
            Findings = findings,
        };
    }

    public static SecondOpinionRecord NotCheckedRecord(SpecSource source, string function, string modelA, string modelB, string reason)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(modelA);
        ArgumentNullException.ThrowIfNull(modelB);
        ArgumentNullException.ThrowIfNull(reason);
        return new SecondOpinionRecord(PromiseFingerprint(source, function) ?? string.Empty, modelA, modelB, SecondOpinionRecord.NotChecked, [])
        {
            Function = function,
            Reason = reason,
        };
    }

    private static async Task<SecondOpinionComparison> CompareOneAsync(
        SpecSource source,
        string function,
        SpecBudget budget,
        string first,
        string? firstLines,
        string second,
        string? secondLines,
        CancellationToken cancellationToken)
    {
        if (firstLines is null || secondLines is null)
        {
            return new SecondOpinionComparison(first, second, ProbeAnswer.NotChecked, [], (firstLines is null ? first : second) + ": " + SpecProbes.NoEnsures);
        }

        ProbeResult result = await SpecProbes.CompareAsync(source, function, budget, firstLines, secondLines, cancellationToken).ConfigureAwait(false);
        return new SecondOpinionComparison(first, second, result.Answer, result.Inputs, result.Reason);
    }

    private static string? Ensures(IReadOnlyList<string> lines)
    {
        string[] ensures = [.. lines.Where(static l => l.StartsWith("ensures ", StringComparison.Ordinal))];
        return ensures.Length == 0 ? null : string.Join("\n", ensures);
    }

    private static string? FileEnsures(SpecSource source, string function)
    {
        SyntaxTree tree = Parse(source.Text, source.Path);
        if (Find(tree, function) is not { } node)
        {
            return null;
        }

        string[] lines = [.. new FunctionSyntax(node).Promises
            .Where(static p => !p.IsRequires && p.Condition is not null)
            .Select(p => "ensures " + Formatter.OneLine(tree, p.Condition!))];
        return lines.Length == 0 ? null : string.Join("\n", lines);
    }

    private static string FindingId(string function, string detail)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(function + "\n" + FindingKind + "\n" + detail));
        return $"{function}-{FindingKind}-{Convert.ToHexStringLower(hash)[..4]}";
    }

    private static SyntaxTree Parse(string text, string path) => Parser.Parse(new SourceFile(path, text.ReplaceLineEndings("\n")));

    private static async Task<CheckedProgram?> CheckProgramAsync(SpecSource source, SyntaxTree tree, CancellationToken cancellationToken) =>
        source.CheckProgram is { } check
            ? await check(tree.File.Path, tree.File.Text, cancellationToken).ConfigureAwait(false)
            : null;

    private static async Task<CheckedFile> CheckAsync(SpecSource source, SyntaxTree tree, CancellationToken cancellationToken) =>
        source.Check is { } check
            ? await check(tree, cancellationToken).ConfigureAwait(false)
            : await DeepWork.RunAsync(() => Checker.Check(tree), cancellationToken).ConfigureAwait(false);

    private static Diagnostic? FirstError(SyntaxTree tree, CheckedFile checkedFile) =>
        tree.Diagnostics.Concat(checkedFile.AllDiagnostics).FirstOrDefault(static d => d.Severity == Severity.Error);

    private static SyntaxNode? Find(SyntaxTree tree, string function)
    {
        foreach ((string name, SyntaxNode node) in Declared(tree))
        {
            if (string.Equals(name, function, StringComparison.Ordinal))
            {
                return node;
            }
        }

        return null;
    }

    private static IEnumerable<(string Name, SyntaxNode Node)> Declared(SyntaxTree tree)
    {
        foreach (SyntaxNode item in new FileSyntax(tree.Root).Items)
        {
            if (item.Kind == SyntaxKind.FunctionDeclaration && !new FunctionSyntax(item).IsLemma)
            {
                yield return (tree.TextOf(new FunctionSyntax(item).Name), item);
            }
            else if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration
                && item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } owner)
            {
                foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes())).Where(static n => n.Kind == SyntaxKind.FunctionDeclaration))
                {
                    if (!new FunctionSyntax(member).IsLemma)
                    {
                        yield return (tree.TextOf(owner) + "." + tree.TextOf(new FunctionSyntax(member).Name), member);
                    }
                }
            }
        }
    }

    private static string IntentOf(SyntaxTree tree, SyntaxNode node)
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

            lines.Insert(0, text[CommentStart.Length..].Trim());
        }

        return string.Join(" ", lines.Where(static l => l.Length > 0));
    }
}
