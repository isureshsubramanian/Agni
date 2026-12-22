using System.Security.Cryptography;
using System.Text;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Lock;

public enum ReadBackAnswer
{
    Same,
    Different,
    Failed,
}

public sealed record ReadBackResult(
    string Function,
    ReadBackAnswer Answer,
    string Reading,
    string IntentLine,
    string Reason,
    SpecFinding? Finding);

public sealed record ReadBackRun(IReadOnlyList<ReadBackResult> Results, IReadOnlyList<string> Lines)
{
    public IReadOnlyList<SpecFinding> Findings =>
        [.. Results.Where(static r => r.Finding is not null).Select(static r => r.Finding!)];
}

public static class ReadBack
{
    public const string Kind = "read-back";

    public const string ReadPurpose = "read-back";

    public const string ComparePurpose = "same-meaning";

    public const string SkippedLine = "read-back skipped: no AI model is connected";

    public const string Advice = "reword the promise or the intent line so that both say the same thing";

    private static readonly string CommentStart = new('/', 2);

    public static async Task<ReadBackRun> RunAllAsync(
        IModelConnection? connection,
        SyntaxTree tree,
        IEnumerable<(string Name, FunctionSyntax Function)> functions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(functions);
        cancellationToken.ThrowIfCancellationRequested();
        if (connection is null)
        {
            return new ReadBackRun([], [SkippedLine]);
        }

        var results = new List<ReadBackResult>();
        var lines = new List<string>();
        foreach ((string name, FunctionSyntax function) in functions)
        {
            ReadBackResult? result = await CheckAsync(connection, tree, function, name, cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                continue;
            }

            results.Add(result);
            if (result.Answer == ReadBackAnswer.Failed)
            {
                lines.Add($"read-back not done for {name}: {result.Reason.ReplaceLineEndings(" ")}");
            }
        }

        return new ReadBackRun(results, lines);
    }

    public static async Task<ReadBackResult?> CheckAsync(
        IModelConnection connection,
        SyntaxTree tree,
        FunctionSyntax function,
        string functionName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(functionName);
        cancellationToken.ThrowIfCancellationRequested();

        string? intent = IntentLine(tree, function);
        IReadOnlyList<string> promiseTexts = PromiseTexts(tree, function);
        if (intent is null || promiseTexts.Count == 0)
        {
            return null;
        }

        var readRequest = new ModelRequest(ReadPurpose, [Header(tree, function), .. promiseTexts], ModelReplies.SentenceShape);
        ModelCallResult reading = await ModelReplies.AskAsync(connection, readRequest, cancellationToken).ConfigureAwait(false);
        if (!reading.Ok)
        {
            return new ReadBackResult(functionName, ReadBackAnswer.Failed, string.Empty, intent, string.Join("; ", reading.Problems), null);
        }

        string sentence = reading.Reply.Trim();
        var compareRequest = new ModelRequest(ComparePurpose, [sentence, intent], ModelReplies.YesNoWhyShape);
        ModelCallResult comparison = await ModelReplies.AskAsync(connection, compareRequest, cancellationToken).ConfigureAwait(false);
        if (!comparison.Ok || !ModelReplies.TryParseYesNoWhy(comparison.Reply, out bool same, out string why))
        {
            string problem = comparison.Ok ? "the model reply is not 'yes' or 'no' with a reason" : string.Join("; ", comparison.Problems);
            return new ReadBackResult(functionName, ReadBackAnswer.Failed, sentence, intent, problem, null);
        }

        if (same)
        {
            return new ReadBackResult(functionName, ReadBackAnswer.Same, sentence, intent, why, null);
        }

        string message =
            $"{functionName}: the promise may not say what the intent line says. "
            + $"The promise reads as: \"{sentence}\" The intent line says: \"{intent}\" Why they differ: {why}";
        var finding = new SpecFinding(
            FindingId(functionName, string.Join("\n", promiseTexts) + "\n" + intent),
            functionName,
            Kind,
            message,
            Advice,
            []);
        return new ReadBackResult(functionName, ReadBackAnswer.Different, sentence, intent, why, finding);
    }

    public static string? IntentLine(SyntaxTree tree, FunctionSyntax function)
    {
        ArgumentNullException.ThrowIfNull(tree);
        int line = tree.File.GetLine(function.Node.Span.Start);
        if (line <= 1)
        {
            return null;
        }

        string above = tree.File.GetLineText(line - 1).Trim();
        if (!above.StartsWith(CommentStart, StringComparison.Ordinal))
        {
            return null;
        }

        string text = above[CommentStart.Length..].Trim();
        return text.Length == 0 ? null : text;
    }

    public static IReadOnlyList<string> PromiseTexts(SyntaxTree tree, FunctionSyntax function)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var texts = new List<string>();
        foreach (PromiseSyntax promise in function.Promises)
        {
            if (promise.Condition is not { } condition)
            {
                continue;
            }

            texts.Add((promise.IsRequires ? "requires " : "ensures ") + Formatter.OneLine(tree, condition));
        }

        return texts;
    }

    public static string Header(SyntaxTree tree, FunctionSyntax function)
    {
        ArgumentNullException.ThrowIfNull(tree);
        return SheetBuilder.Header(tree, function.Node);
    }

    private static string FindingId(string function, string detail)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(function + "\n" + Kind + "\n" + detail));
        string shortHex = Convert.ToHexStringLower(hash)[..4];
        return $"{function}-{Kind}-{shortHex}";
    }
}
