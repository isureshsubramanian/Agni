using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record SecondOpinionRunResult(IReadOnlyList<SecondOpinionRecord> Records, string Message, int ExitCode)
{
    public IEnumerable<SpecFinding> Findings => Records.SelectMany(static r => r.Findings);
}

public static class SecondOpinionRun
{
    public const string FewerThanTwoConnections =
        "the second opinion needs two model connections: set AGNI_MODEL_A and AGNI_MODEL_B to the programs to ask; nothing was asked";

    public const int FewerThanTwoExitCode = 2;

    public const int AgreeExitCode = 0;

    public const int FindingExitCode = 1;

    public static async Task<SecondOpinionRunResult> RunFileAsync(
        SpecSource source,
        IReadOnlyList<IModelConnection> connections,
        SpecBudget budget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(budget);
        if (connections.Count < 2)
        {
            return new SecondOpinionRunResult([], FewerThanTwoConnections, FewerThanTwoExitCode);
        }

        var records = new List<SecondOpinionRecord>();
        foreach (string function in SecondOpinion.FunctionsWithIntent(source))
        {
            records.Add(await AskAndCompareAsync(source, function, connections[0], connections[1], budget, cancellationToken).ConfigureAwait(false));
        }

        return Finish(records);
    }

    public static async Task<SecondOpinionRunResult> RunAsync(
        SpecSource source,
        string function,
        IReadOnlyList<IModelConnection> connections,
        SpecBudget budget,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(budget);
        if (connections.Count < 2)
        {
            return new SecondOpinionRunResult([], FewerThanTwoConnections, FewerThanTwoExitCode);
        }

        return Finish([await AskAndCompareAsync(source, function, connections[0], connections[1], budget, cancellationToken).ConfigureAwait(false)]);
    }

    private static SecondOpinionRunResult Finish(IReadOnlyList<SecondOpinionRecord> records)
    {
        int findings = records.Sum(static r => r.Findings.Count);
        string message = string.Join(
            "\n",
            records.Select(static r => r.Function + ": second opinion " + r.Outcome
                + (r.Inputs.Count > 0 ? " for " + string.Join(", ", r.Inputs.Select(static i => i.Name + " = " + i.Value)) : string.Empty)
                + (r.Reason.Length > 0 && r.Outcome != SecondOpinionRecord.Agree ? " (" + r.Reason + ")" : string.Empty)));
        return new SecondOpinionRunResult(records, message, findings > 0 ? FindingExitCode : AgreeExitCode);
    }

    private static async Task<SecondOpinionRecord> AskAndCompareAsync(
        SpecSource source,
        string function,
        IModelConnection modelA,
        IModelConnection modelB,
        SpecBudget budget,
        CancellationToken cancellationToken)
    {
        (SecondOpinionQuestion? question, string reason) = await SecondOpinion.QuestionAsync(source, function, cancellationToken).ConfigureAwait(false);
        if (question is null)
        {
            return SecondOpinion.NotCheckedRecord(source, function, modelA.Name, modelB.Name, reason);
        }

        SecondOpinionAnswer answerA = await AskOneAsync(source, question, modelA, cancellationToken).ConfigureAwait(false);
        SecondOpinionAnswer answerB = await AskOneAsync(source, question, modelB, cancellationToken).ConfigureAwait(false);
        return await SecondOpinion.CompareAsync(source, function, budget, answerA, answerB, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<SecondOpinionAnswer> AskOneAsync(
        SpecSource source,
        SecondOpinionQuestion question,
        IModelConnection connection,
        CancellationToken cancellationToken)
    {
        var request = new ModelRequest(SecondOpinion.Purpose, SecondOpinion.RequestTexts(question), ModelReplies.PromiseLinesShape);
        ModelCallResult first = await ModelReplies.AskAsync(connection, request, cancellationToken).ConfigureAwait(false);
        if (!first.Ok)
        {
            return new SecondOpinionAnswer(connection.Name, [], string.Join("; ", first.Problems));
        }

        SecondOpinionAnswer answer = await SecondOpinion.CheckAnswerAsync(source, question.Function, connection.Name, first.Reply, cancellationToken).ConfigureAwait(false);
        if (answer.IsUsable)
        {
            return answer;
        }

        var retry = new ModelRequest(SecondOpinion.Purpose, SecondOpinion.RetryTexts(question, first.Reply, answer.Problem!), ModelReplies.PromiseLinesShape);
        ModelCallResult second = await ModelReplies.AskAsync(connection, retry, cancellationToken).ConfigureAwait(false);
        return second.Ok
            ? await SecondOpinion.CheckAnswerAsync(source, question.Function, connection.Name, second.Reply, cancellationToken).ConfigureAwait(false)
            : new SecondOpinionAnswer(connection.Name, [], string.Join("; ", second.Problems));
    }
}
