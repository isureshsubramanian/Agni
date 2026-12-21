using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public static class SpecProbes
{
    public const string NotCheckedReason =
        "promises that use old(...), mut or owned parameters, async or generic functions and lemmas are not checked";

    public const string MemberNotChecked = "functions written inside a record, choice or keeper are not checked by probes yet";

    public const string NoSuchFunction = "there is no function in the file named ";

    public const string FileHasErrors = "the file has errors, so nothing was checked";

    public const string CopyHasErrors = "the probe did not compile: ";

    public const string NoEnsures = "the function has no ensures line";

    public const string NoResult = "the function gives back no value";

    public const string NotARecord = "the result is not a record declared in this file";

    public const string NoSuchField = "the result record has no field named ";

    public const string LineDoesNotParse = "this is not one promise line: ";

    public const string RequiresNotCompared = "only ensures lines are compared; this promise has a requires line";

    public const string BudgetUsed = "the work budget for this run was used up before this was tried";

    public const string NoVerdict = "the probe gave no verdict";

    public const string ResultInputName = "result";

    public static async Task<ProbeResult> ImpossibleAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (Prepare(source, function, budget) is not { } subject)
        {
            return Refused(source, function);
        }

        string probe = subject.ProbeName(budget);
        string text = Probe(probe, subject.Parameters, null, [.. subject.Requires.Select(static c => c.Text)], ["false"], null);
        return await RunAsync(source, subject, [(probe, text)], budget, [], cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProbeResult> SaysNothingAsync(SpecSource source, string function, SpecBudget budget, CancellationToken cancellationToken) =>
        await PlainAsync(source, function, budget, null, cancellationToken).ConfigureAwait(false);

    public static async Task<ProbeResult> CaseSaysNothingAsync(SpecSource source, string function, SpecBudget budget, string caseText, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caseText);
        return await PlainAsync(source, function, budget, caseText, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProbeResult> FieldSaysNothingAsync(SpecSource source, string function, SpecBudget budget, string field, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (Prepare(source, function, budget) is not { } subject)
        {
            return Refused(source, function);
        }

        if (subject.Ensures.Count == 0)
        {
            return NotChecked(NoEnsures);
        }

        if (subject.ResultTypeText is not { } resultType)
        {
            return NotChecked(NoResult);
        }

        if (subject.Record(resultType) is not { } record)
        {
            return NotChecked(NotARecord);
        }

        if (!record.Fields.Any(f => string.Equals(f.Name, field, StringComparison.Ordinal)))
        {
            return NotChecked(NoSuchField + field);
        }

        string r = subject.FreshName("r", []);
        string x = subject.FreshName("x", []);
        string fieldType = record.Fields.First(f => string.Equals(f.Name, field, StringComparison.Ordinal)).Type;
        string rebuilt = record.Name + "(" + string.Join(", ", record.Fields.Select(f => f.Name + ": " + (string.Equals(f.Name, field, StringComparison.Ordinal) ? x : r + "." + f.Name))) + ")";
        string probe = subject.ProbeName(budget);
        string text = Probe(
            probe,
            [.. subject.Parameters, new ProbeParameter(r, resultType), new ProbeParameter(x, fieldType)],
            resultType,
            [.. subject.Requires.Select(static c => c.Text), .. subject.Ensures.Select(c => c.WithResultAs(r))],
            [.. subject.Ensures.Select(static c => c.Text)],
            "return " + rebuilt);
        return await RunAsync(source, subject, [(probe, text)], budget, [(r, ResultInputName), (x, field)], cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProbeResult> CompareAsync(SpecSource source, string function, SpecBudget budget, string promiseA, string promiseB, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(promiseA);
        ArgumentNullException.ThrowIfNull(promiseB);
        if (Prepare(source, function, budget) is not { } subject)
        {
            return Refused(source, function);
        }

        (IReadOnlyList<ProbeCondition> a, string? problemA) = ProbeSubject.ParseLines(promiseA);
        (IReadOnlyList<ProbeCondition> b, string? problemB) = ProbeSubject.ParseLines(promiseB);
        if ((problemA ?? problemB) is { } problem)
        {
            return NotChecked(problem);
        }

        if (a.Concat(b).Any(static c => c.IsRequires))
        {
            return NotChecked(RequiresNotCompared);
        }

        string? resultType = subject.ResultTypeText;
        string r = subject.FreshName("r", [.. a, .. b]);
        string first = subject.ProbeName(budget);
        string second = subject.ProbeName(budget);
        return await RunAsync(
            source,
            subject,
            [(first, Direction(first, a, b)), (second, Direction(second, b, a))],
            budget,
            [(r, ResultInputName)],
            cancellationToken).ConfigureAwait(false);

        string Direction(string name, IReadOnlyList<ProbeCondition> from, IReadOnlyList<ProbeCondition> to) =>
            resultType is null
                ? Probe(name, subject.Parameters, null, [.. subject.Requires.Select(static c => c.Text), .. from.Select(static c => c.Text)], [.. to.Select(static c => c.Text)], null)
                : Probe(
                    name,
                    [.. subject.Parameters, new ProbeParameter(r, resultType)],
                    resultType,
                    [.. subject.Requires.Select(static c => c.Text), .. from.Select(c => c.WithResultAs(r))],
                    [.. to.Select(static c => c.Text)],
                    "return " + r);
    }

    public static async Task<ProbeResult> CandidateHoldsAsync(SpecSource source, string function, SpecBudget budget, string ensuresLine, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ensuresLine);
        if (Prepare(source, function, budget) is not { } subject)
        {
            return Refused(source, function);
        }

        (IReadOnlyList<ProbeCondition> lines, string? problem) = ProbeSubject.ParseLines(ensuresLine);
        if (problem is not null)
        {
            return NotChecked(problem);
        }

        if (lines is not [{ IsRequires: false } candidate])
        {
            return NotChecked(LineDoesNotParse + ensuresLine.Trim());
        }

        string probe = subject.ProbeName(budget);
        var text = new StringBuilder(Header(probe, subject.Parameters, subject.ResultTypeText));
        foreach (ProbeCondition requires in subject.Requires)
        {
            text.Append("\n    requires ").Append(requires.Text);
        }

        text.Append("\n    ensures ").Append(candidate.Text).Append('\n').Append(subject.Tree.TextOf(subject.Function.Body)).Append('\n');
        return await RunAsync(source, subject, [(probe, text.ToString())], budget, [], cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ProbeResult> PlainAsync(SpecSource source, string function, SpecBudget budget, string? caseText, CancellationToken cancellationToken)
    {
        if (Prepare(source, function, budget) is not { } subject)
        {
            return Refused(source, function);
        }

        if (subject.Ensures.Count == 0)
        {
            return NotChecked(NoEnsures);
        }

        IReadOnlyList<ProbeCondition> extra = [];
        if (caseText is not null)
        {
            (extra, string? problem) = ProbeSubject.ParseLines(caseText);
            if (problem is not null)
            {
                return NotChecked(problem);
            }

            if (extra is not [_])
            {
                return NotChecked(LineDoesNotParse + caseText.Trim());
            }
        }

        string[] requires = [.. subject.Requires.Select(static c => c.Text), .. extra.Select(static c => c.Text)];
        string[] ensures = [.. subject.Ensures.Select(static c => c.Text)];
        string probe = subject.ProbeName(budget);
        if (subject.ResultTypeText is not { } resultType)
        {
            return await RunAsync(source, subject, [(probe, Probe(probe, subject.Parameters, null, requires, ensures, null))], budget, [], cancellationToken).ConfigureAwait(false);
        }

        string r = subject.FreshName("r", extra);
        string text = Probe(probe, [.. subject.Parameters, new ProbeParameter(r, resultType)], resultType, requires, ensures, "return " + r);
        return await RunAsync(source, subject, [(probe, text)], budget, [(r, ResultInputName)], cancellationToken).ConfigureAwait(false);
    }

    private static ProbeSubject? Prepare(SpecSource source, string function, SpecBudget budget)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(function);
        ArgumentNullException.ThrowIfNull(budget);
        return ProbeSubject.Find(source, function).Subject;
    }

    private static ProbeResult Refused(SpecSource source, string function) => NotChecked(ProbeSubject.Find(source, function).Reason);

    private static ProbeResult NotChecked(string reason) => new(ProbeAnswer.NotChecked, [], reason);

    private static string Header(string name, IReadOnlyList<ProbeParameter> parameters, string? resultType) =>
        "fn " + name + "(" + string.Join(", ", parameters.Select(static p => p.Name + ": " + p.Type)) + ")" + (resultType is null ? string.Empty : " -> " + resultType);

    private static string Probe(string name, IReadOnlyList<ProbeParameter> parameters, string? resultType, IReadOnlyList<string> requires, IReadOnlyList<string> ensures, string? body)
    {
        var text = new StringBuilder(Header(name, parameters, resultType));
        foreach (string line in requires)
        {
            text.Append("\n    requires ").Append(line);
        }

        foreach (string line in ensures)
        {
            text.Append("\n    ensures ").Append(line);
        }

        text.Append("\n{\n");
        if (body is not null)
        {
            text.Append("    ").Append(body).Append('\n');
        }

        return text.Append("}\n").ToString();
    }

    private static async Task<ProbeResult> RunAsync(
        SpecSource source,
        ProbeSubject subject,
        IReadOnlyList<(string Name, string Text)> probes,
        SpecBudget budget,
        IReadOnlyList<(string Generated, string Shown)> inputNames,
        CancellationToken cancellationToken)
    {
        if (budget.IsExhausted)
        {
            return NotChecked(BudgetUsed);
        }

        string copy = subject.Text.TrimEnd('\n') + "\n\n" + string.Join("\n", probes.Select(static p => p.Text));
        (CoreProgram? program, string? error) = await LowerAsync(source, copy, cancellationToken).ConfigureAwait(false);
        if (program is null)
        {
            return NotChecked(error!);
        }

        var names = probes.Select(static p => p.Name).ToHashSet(StringComparer.Ordinal);
        names = program.Functions.Where(f => program.SourceOf(f) == program.Source && names.Contains(program.NameInFile(f)))
            .Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        var options = new VerifyOptions
        {
            OnlyFunctions = names,
            FileWorkBudget = Math.Min(Verifier.FileWorkBudget, budget.Remaining),
        };
        VerificationReport report = await Counterexamples.VerifyAsync(program, options, runMain: false, new ReplayRuns(), null, SolverBudget.Default, cancellationToken)
            .ConfigureAwait(false);
        budget.Spend(report.TotalWork);
        return Read(report, names, inputNames);
    }

    internal static async Task<bool> AllProvedWithCandidateAsync(SpecSource source, int candidateStart, SpecBudget budget, CancellationToken cancellationToken)
    {
        if (budget.IsExhausted || await LowerAsync(source, source.Text, cancellationToken).ConfigureAwait(false) is not { Program: { } program })
        {
            return false;
        }

        var options = new VerifyOptions { FileWorkBudget = Math.Min(Verifier.FileWorkBudget, budget.Remaining) };
        VerificationReport report = await Counterexamples.VerifyAsync(program, options, runMain: true, new ReplayRuns(), null, SolverBudget.Default, cancellationToken)
            .ConfigureAwait(false);
        budget.Spend(report.TotalWork);
        return report.AllProved
            && report.Results.All(static result => result.Counterexample is null)
            && report.Promises.Any(verdict => verdict.Promise.Kind == CorePromiseKind.Ensures
                && program.SourceAt(verdict.Promise.Span) == program.Source
                && program.LocalOffset(verdict.Promise.Span.Start, verdict.Promise.Span) == candidateStart);
    }

    private static async Task<(CoreProgram? Program, string? Error)> LowerAsync(SpecSource source, string copy, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, copy)), cancellationToken).ConfigureAwait(false);
        CheckedProgram? checkedProgram = source.CheckProgram is { } checkProgram
            ? await checkProgram(source.Path, copy, cancellationToken).ConfigureAwait(false)
            : null;
        CheckedFile checkedFile = checkedProgram?.EntryFile ?? (source.Check is { } check
            ? await check(tree, cancellationToken).ConfigureAwait(false)
            : await DeepWork.RunAsync(() => Checker.Check(tree), cancellationToken).ConfigureAwait(false));
        if ((checkedProgram?.AllDiagnostics ?? checkedFile.AllDiagnostics).FirstOrDefault(static d => d.Severity == Severity.Error) is { } error)
        {
            return (null, CopyHasErrors + error.Code + " " + error.Message);
        }

        CoreProgram program = await DeepWork.RunAsync(() => checkedProgram is null ? CoreLowering.Lower(checkedFile) : CoreLowering.Lower(checkedProgram), cancellationToken).ConfigureAwait(false);
        return (source.PrepareVerification?.Invoke(program) ?? program, null);
    }

    private static ProbeResult Read(VerificationReport report, HashSet<string> names, IReadOnlyList<(string Generated, string Shown)> inputNames)
    {
        PromiseVerdict[] verdicts = [.. report.Promises.Where(p => names.Contains(p.Function) && p.Promise.Kind == CorePromiseKind.Ensures)];
        if (verdicts.Length == 0)
        {
            return NotChecked(NoVerdict);
        }

        if (verdicts.FirstOrDefault(static v => v.IsBroken) is { Counterexample: { } broken })
        {
            return new ProbeResult(ProbeAnswer.DoesNotHold, [.. broken.Inputs.Select(i => (Shown(i.Name, inputNames), i.Text))], string.Empty);
        }

        return verdicts.FirstOrDefault(static v => !v.Proved) is { } open
            ? NotChecked(open.Reason)
            : new ProbeResult(ProbeAnswer.Holds, [], Verifier.ProvedReason);
    }

    private static string Shown(string name, IReadOnlyList<(string Generated, string Shown)> inputNames)
    {
        foreach ((string generated, string shown) in inputNames)
        {
            if (string.Equals(name, generated, StringComparison.Ordinal))
            {
                return shown;
            }

            if (name.Length > generated.Length && name.StartsWith(generated, StringComparison.Ordinal) && name[generated.Length] is '.' or '[')
            {
                return shown + name[generated.Length..];
            }
        }

        return name;
    }
}
