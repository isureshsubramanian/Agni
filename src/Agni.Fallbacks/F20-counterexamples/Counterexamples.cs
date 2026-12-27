using System.Numerics;
using Agni.Core;
using Agni.Obligations;
using Agni.Prover;
using Agni.Runtime;

namespace Agni.Fallbacks;

public static class Counterexamples
{
    public const long StepBudget = 1_000_000;

    public const int MostReplays = 200;

    public const string OverflowPhrase = "whole-number overflow";

    public const string DivisionPhrase = "division by zero";

    public const string ShiftPhrase = "shift count out of range";

    public const string RoundPhrase = "decimal does not fit in a whole number";

    public const string TextIndexPhrase = "text index out of range";

    public const string EmptyTextPhrase = "the text to look for is empty";

    public const string ListIndexPhrase = "list index out of range";

    public const int MostListItems = 1_000;

    public const int MostFills = 8;

    public static Task<VerificationReport> VerifyAsync(CoreProgram program, bool runMain, CancellationToken cancellationToken) =>
        VerifyAsync(program, runMain, new ReplayRuns(), null, null, cancellationToken);

    public static Task<VerificationReport> VerifyAsync(
        CoreProgram program, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, CancellationToken cancellationToken) =>
        VerifyAsync(program, runMain, runs, progress, SolverBudget.Default, cancellationToken);

    public static async Task<VerificationReport> VerifyAsync(
        CoreProgram program, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, SolverBudget? solver, CancellationToken cancellationToken) =>
        await VerifyAsync(program, VerifyOptions.Default, runMain, runs, progress, solver, cancellationToken).ConfigureAwait(false);

    public static async Task<VerificationReport> VerifyAsync(
        CoreProgram program, VerifyOptions options, bool runMain, ReplayRuns runs, Action<ProofProgress>? progress, SolverBudget? solver, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(runs);
        VerificationReport report = await Diagnostics.DeepWork.RunAsync(() => Verifier.Verify(program, options, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        VerificationReport replayed = await ReplayAsync(program, report, runMain, runs, cancellationToken).ConfigureAwait(false);
        if (solver is null || replayed.Results.All(static result => result.Proved || result.Counterexample is not null))
        {
            return replayed;
        }

        long remaining = Math.Max(0, options.FileWorkBudget - report.ProofWork);
        SolverBudget adjusted = solver with
        {
            FileWork = Math.Min(solver.FileWork, remaining),
            GoalWork = Math.Min(solver.GoalWork, remaining),
        };
        VerifyOptions afterReplayOptions = options with { FileWorkBudget = remaining };
        VerificationReport solved = await Diagnostics.DeepWork.RunAsync(
            () => Verifier.VerifyAfterReplay(program, replayed, adjusted, afterReplayOptions, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
        VerificationReport final = await ReplayAsync(program, solved, runMain, runs, cancellationToken).ConfigureAwait(false);
        return final with { ProofWork = report.ProofWork + solved.ProofWork, SolverWork = solved.SolverWork };
    }

    public static Task<VerificationReport> ReplayAsync(CoreProgram program, VerificationReport report, bool runMain, CancellationToken cancellationToken) =>
        ReplayAsync(program, report, runMain, new ReplayRuns(), cancellationToken);

    public static async Task<VerificationReport> ReplayAsync(CoreProgram program, VerificationReport report, bool runMain, ReplayRuns runs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(runs);
        var replay = new Replay(program, runMain, runs);
        List<ObligationResult> results = [.. report.Results];
        bool changed = false;
        IReadOnlySet<string>? only = report.OnlyFunctions;
        foreach (int position in Enumerable.Range(0, results.Count).OrderBy(i => report.Results[i].Obligation.ComesLast))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObligationResult result = report.Results[position];
            if (!Verifier.IsNamedOrLifted(result.Obligation.Function, only))
            {
                continue;
            }

            ObligationResult judged = await replay.JudgeAsync(result, position, cancellationToken).ConfigureAwait(false);
            changed |= !ReferenceEquals(judged, result);
            results[position] = judged;
        }

        changed |= await replay.RefillAsync(results, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<LoopVerdict> loops = await replay.BreakInvariantsAsync(report.Loops, cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(loops, report.Loops))
        {
            report = report with { Loops = loops };
            changed = true;
        }

        changed |= await replay.BreakFromMainAsync(results, only, cancellationToken).ConfigureAwait(false);
        return changed ? Verifier.RebuildReport(program, report, results, cancellationToken) : report;
    }
}

public sealed class ReplayRuns
{
    internal Dictionary<string, (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise)> Tests { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise)> Fixed { get; } = new(StringComparer.Ordinal);

    public int Made { get; internal set; }
}

internal sealed partial class Replay
{
    private readonly CoreProgram program;

    private readonly ForeignReach reach;

    private readonly Dictionary<string, (Counterexample? Broken, string Note)> seen = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise)> testRuns;

    private readonly Dictionary<string, (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise)> fixedRuns;

    private const int MostRangeDepth = 64;

    private const int MostRangeParents = 32;

    private readonly ReplayRuns shared;

    private readonly List<PendingFill> pending = [];

    private readonly Dictionary<string, FillEdges> edges = new(StringComparer.Ordinal);

    private readonly bool runMain;

    private int runs;

    public Replay(CoreProgram program, bool runMain, ReplayRuns shared)
    {
        this.program = program;
        this.runMain = runMain;
        this.shared = shared;
        testRuns = shared.Tests;
        fixedRuns = shared.Fixed;
        reach = new ForeignReach(program);
    }

    public async Task<ObligationResult> JudgeAsync(ObligationResult result, int position, CancellationToken cancellationToken)
    {
        if (result.Counterexample is not null || result.Obligation.Kind is ObligationKind.TwinLemma or ObligationKind.TwinSafety or ObligationKind.DotNetNumber || (result.Obligation.Kind == ObligationKind.InnerCheck && result.Obligation.Check is not ({ Kind: CoreCheckKind.Assert } or { IsRangeFit: true } or { IsUnwrap: true })))
        {
            return result;
        }

        if (!result.Proved && result.Obligation is { Test: { } test }
            && (result.Obligation.Kind == ObligationKind.Requires || result.Obligation.Check is { IsRangeFit: true }))
        {
            (Counterexample? stopped, string why) = await TestAsync(result.Obligation, test, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false);
            return stopped is not null
                ? Broke(result, stopped)
                : result with { Reason = result.Reason + "; " + why };
        }

        if (!result.Proved && result.Obligation.Test is null && reach.UsesDatabase(result.Obligation.Function))
        {
            return result.ReliesOnUnproved ? result
                : result with { Reason = result.Reason + "; " + program.ShownName(result.Obligation.Function) + " was not run, because " + DatabaseUse.NotRun };
        }

        if (runMain && !result.Proved
            && result.Obligation.Test is null
            && (result.Obligation is { Kind: ObligationKind.Requires, Check: not null }
                || result.Obligation.Kind is ObligationKind.Ensures or ObligationKind.InvariantStart or ObligationKind.InvariantKept)
            && program.FindFunction(result.Obligation.Function) is { Parameters.Count: 0 } caller)
        {
            (Counterexample? stopped, string why) = await FixedAsync(result.Obligation, caller, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false);
            return stopped is not null
                ? Broke(result, stopped)
                : result with { Reason = result.Reason + "; " + why };
        }

        if (runMain && !result.Proved
            && result.Obligation is { Test: null, Kind: ObligationKind.Overflow or ObligationKind.DivisorNotZero or ObligationKind.ShiftCount or ObligationKind.RoundFits or ObligationKind.TextInRange or ObligationKind.ListInRange or ObligationKind.InnerCheck or ObligationKind.KeeperInvariant }
            && program.FindFunction(result.Obligation.Function) is { Parameters.Count: 0 } alone)
        {
            (Counterexample? stopped, string why) = await FixedAsync(result.Obligation, alone, false, cancellationToken).ConfigureAwait(false);
            return stopped is not null
                ? Broke(result, stopped)
                : result with { Reason = result.Reason + "; " + why };
        }

        if (!result.Proved && result.Obligation.Kind == ObligationKind.Twin && result.Obligation.Inputs.Count == 0
            && program.FindFunction(result.Obligation.Function) is { Parameters.Count: 0 } twin)
        {
            (Counterexample? twinBroken, string twinNote) = await RunAsync(result.Obligation, twin, [], "no inputs", new FillChoice(0), cancellationToken).ConfigureAwait(false);
            return twinBroken is null ? result with { Reason = result.Reason + "; " + twinNote } : Broke(result, twinBroken);
        }

        if (result.Proved || result.Obligation.Inputs.Count == 0)
        {
            return result;
        }

        if (result.Obligation.Inputs.Any(static input => input.Parameter.Type.Kind == CoreTypeKind.Seq))
        {
            return result with { Reason = result.Reason + "; " + ValueMaker.SequenceInputReason };
        }

        if (result.Candidate is not { } candidate)
        {
            if (result.CandidateProblem is { } problem && Searchable(result.Obligation))
            {
                SearchOutcome near = await SearchAsync(result.Obligation, Candidate.None, special: false, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false);
                SearchOutcome far = near.Broken is null
                    ? await SearchAsync(result.Obligation, Candidate.None, special: true, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false)
                    : new SearchOutcome(null, []);
                if ((near.Broken ?? far.Broken) is { } found)
                {
                    return Broke(result, found);
                }

                int count = near.Tried.Count + far.Tried.Count;
                return count > 0
                    ? result with
                    {
                        Reason = result.Reason + "; " + problem + "; " + SearchNote(program.ShownName(result.Obligation.Function), near.Tried.Concat(far.Tried), count),
                        SearchInputCount = count,
                    }
                    : result with { Reason = result.Reason + "; " + problem };
            }

            return result.CandidateProblem is { } unpicked ? result with { Reason = result.Reason + "; " + unpicked } : result;
        }

        bool searchable = Searchable(result.Obligation);
        bool deferred = searchable && await SpecialCandidateAsync(result.Obligation, candidate, cancellationToken).ConfigureAwait(false);
        var plain = new FillChoice(0) { Relying = result.ReliesOnUnproved };
        Counterexample? broken = null;
        string note = string.Empty;
        if (!deferred)
        {
            (broken, note) = await TryAsync(result.Obligation, candidate, plain, cancellationToken).ConfigureAwait(false);
        }

        var searched = new List<string>();
        if (broken is null && searchable)
        {
            SearchOutcome near = await SearchAsync(result.Obligation, candidate, special: false, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false);
            broken = near.Broken;
            searched.AddRange(near.Tried);
            if (broken is null)
            {
                SearchOutcome far = await SearchAsync(result.Obligation, candidate, special: true, result.ReliesOnUnproved, cancellationToken).ConfigureAwait(false);
                broken = far.Broken;
                searched.AddRange(far.Tried);
            }

            if (broken is null && deferred)
            {
                (broken, note) = await TryAsync(result.Obligation, candidate, plain, cancellationToken).ConfigureAwait(false);
            }
        }

        int? searchInputCount = null;
        if (broken is null && searched.Count > 0 && program.FindFunction(result.Obligation.Function) is { } searchedFunction)
        {
            note += "; " + SearchNote(program.ShownName(searchedFunction.Name), searched, searched.Count);
            searchInputCount = searched.Count;
        }

        if (broken is null && plain.Used && plain.Built)
        {
            pending.Add(new PendingFill(position, result, candidate, note, plain.Ran, searchInputCount));
        }

        return broken is not null
            ? Broke(result, broken)
            : result.ReliesOnUnproved ? result : result with { Reason = result.Reason + "; " + note, SearchInputCount = searchInputCount };
    }

    private async Task<bool> SpecialCandidateAsync(Obligation obligation, Candidate candidate, CancellationToken cancellationToken)
    {
        foreach (ParameterInput input in obligation.Inputs.Where(static i => i.Shape is FloatInput))
        {
            MadeInput made = await MakeAsync(input.Shape, RangeShapeOf(input.Parameter), candidate, new FillChoice(0), cancellationToken).ConfigureAwait(false);
            if (made.Value is { } value && Special(value))
            {
                return true;
            }
        }

        return false;
    }

    private static ObligationResult Broke(ObligationResult result, Counterexample broken) =>
        result.ReliesOnUnproved
            ? result with { Counterexample = broken, ReliesOnUnproved = false, Reason = Verifier.CannotHold }
            : result with { Counterexample = broken };

    private async Task<(Counterexample? Broken, string Note)> TryAsync(Obligation obligation, Candidate candidate, FillChoice choice, CancellationToken cancellationToken)
    {
        if (program.FindFunction(obligation.Function) is not { } function)
        {
            return (null, "its function could not be found to run the candidate inputs");
        }

        if (!ValueMaker.HasExamples(function))
        {
            return (null, "the candidate inputs were not run, because the function works for any type");
        }

        if (reach.Reaches(function.Name))
        {
            return (null, "the candidate inputs were not run, because the function calls .NET, directly or through another function, and such a call may change things outside the program");
        }

        if (function.Parameters.Any(static p => p.Type.Kind == CoreTypeKind.Captures))
        {
            return (null, "the candidate inputs were not run, because " + program.ShownName(function.Name) + " uses values from the code around it, which cannot be made from the prover's case yet");
        }

        (List<Generated>? made, string? failure) = await MakeAllAsync(obligation, function, candidate, choice, cancellationToken).ConfigureAwait(false);
        if (made is null)
        {
            return (null, failure ?? string.Empty);
        }

        if (!ValueMaker.ConsistentTypes(function, made))
        {
            return (null, "the candidate needs different types for the same type parameter");
        }

        choice.Built = true;
        string shown = string.Join(", ", obligation.Inputs.SelectMany((input, i) => Listed(function, input, made[i])).Select(static listed => listed.Name + " = " + listed.Text));
        string key = obligation.Kind + "|" + obligation.Span.Start + "|" + obligation.Helper + "|" + function.Name + "|" + shown;
        if (seen.TryGetValue(key, out (Counterexample? Broken, string Note) known))
        {
            return known;
        }

        (Counterexample? Broken, string Note) outcome = await RunAsync(obligation, function, made, shown, choice, cancellationToken).ConfigureAwait(false);
        if (outcome.Broken is null && choice.Variant == 0 && choice.RuleSwapped)
        {
            var unswapped = new FillChoice(0) { Relying = choice.Relying, KeepRuleBreaks = true };
            (List<Generated>? asFound, _) = await MakeAllAsync(obligation, function, candidate, unswapped, cancellationToken).ConfigureAwait(false);
            if (asFound is not null && await RuleNoteAsync(obligation, function, asFound, cancellationToken).ConfigureAwait(false) is { } ruleNote)
            {
                outcome = (null, ruleNote);
            }
        }

        seen[key] = outcome;
        return outcome;
    }

    private async Task<string?> RuleNoteAsync(Obligation obligation, CoreFunction function, List<Generated> made, CancellationToken cancellationToken)
    {
        var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
        for (int i = 0; i < obligation.Inputs.Count; i++)
        {
            CoreLocal parameter = obligation.Inputs[i].Parameter;
            string name = Shown(function, parameter);
            if (await BreaksRangeAsync(made[i].Value!, RangeShapeOf(parameter), name, 0, limits, cancellationToken).ConfigureAwait(false) is { } broken)
            {
                string place = string.Equals(broken.Where, name, StringComparison.Ordinal) ? string.Empty : " in " + broken.Where;
                return broken.Rule.StartsWith(Unchecked, StringComparison.Ordinal)
                    ? "the candidate input " + name + " = " + made[i].Text + " could not be checked against the rule of " + broken.Rule[Unchecked.Length..] + place
                        + ", because checking it calls package code the checker does not run, so it is not reported as broken"
                    : "the candidate input " + name + " = " + made[i].Text + " breaks the rule of " + broken.Rule + place + ", so no caller can pass it and it is not reported as broken";
            }
        }

        return null;
    }

    private async Task<(List<Generated>? Made, string? Failure)> MakeAllAsync(
        Obligation obligation, CoreFunction function, Candidate candidate, FillChoice choice, CancellationToken cancellationToken)
    {
        var made = new List<Generated>();
        foreach (ParameterInput input in obligation.Inputs)
        {
            MadeInput built = await MakeAsync(input.Shape, RangeShapeOf(input.Parameter), candidate, choice, cancellationToken).ConfigureAwait(false);
            if (built.Value is not { } value)
            {
                string typeName = DeclaredTypeName(input.Parameter.Type, RangeShapeOf(input.Parameter));
                string because = built.Problem ?? "it cannot yet build a value of type " + typeName + " for "
                    + Shown(function, input.Parameter) + " from what the prover found";
                return (null, "Agni could not try that case by running " + program.ShownName(function.Name) + ", because " + because
                    + ", so it is not known whether the case is a real mistake; write a test with values near the limits, or add a 'requires' line that rules the case out");
            }

            made.Add(value);
        }

        return (made, null);
    }

    private string DeclaredTypeName(CoreType type, CoreRangeShape? shape)
    {
        if (shape?.Range is { } range)
        {
            return range;
        }

        if (shape is null || shape.Arguments.Count == 0)
        {
            return program.ShownName(type.Name);
        }

        return type.Kind switch
        {
            CoreTypeKind.List => "List<" + DeclaredTypeName(type.Arguments[0], shape.Argument(0)) + ">",
            CoreTypeKind.Set => "Set<" + DeclaredTypeName(type.Arguments[0], shape.Argument(0)) + ">",
            CoreTypeKind.Seq => "Seq<" + DeclaredTypeName(type.Arguments[0], shape.Argument(0)) + ">",
            CoreTypeKind.Map => "Map<" + DeclaredTypeName(type.Arguments[0], shape.Argument(0)) + ", " + DeclaredTypeName(type.Arguments[1], shape.Argument(1)) + ">",
            CoreTypeKind.Choice when program.FindDataType(type.Name) is { Origin: CoreDataOrigin.Option } made
                && made.Cases.FirstOrDefault(static c => c.Fields.Count == 1) is { } some =>
                DeclaredTypeName(some.Fields[0].Type, shape.Argument(0)) + "?",
            CoreTypeKind.Choice when program.FindDataType(type.Name) is { Origin: CoreDataOrigin.Result, Cases.Count: 2 } res =>
                "Result<" + DeclaredResultPart(res.Cases[0], shape.Argument(0)) + ", " + DeclaredResultPart(res.Cases[1], shape.Argument(1)) + ">",
            _ => program.ShownName(type.Name),
        };
    }

    private string DeclaredResultPart(CoreCase part, CoreRangeShape? shape) =>
        part.Fields.Count == 0 ? CoreType.Nothing.Name : DeclaredTypeName(part.Fields[0].Type, shape);

    public async Task<bool> BreakFromMainAsync(List<ObligationResult> results, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        if (!runMain || program.Main is not { Parameters.Count: 0 } entry
            || !ValueMaker.HasExamples(entry) || reach.Reaches(entry.Name))
        {
            return false;
        }

        if (!results.Any(r => !r.Proved && r.Counterexample is null && Verifier.IsNamedOrLifted(r.Obligation.Function, only)))
        {
            return false;
        }

        if (!fixedRuns.TryGetValue(entry.Name, out (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) done))
        {
            if (++runs > Counterexamples.MostReplays)
            {
                return false;
            }

            var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
            CoreRunResult run = await RunCandidateAsync(program, entry, [], limits, cancellationToken).ConfigureAwait(false);
            shared.Made++;
            done = (run.Outcome, (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim(), run.TextIndexPromise);
            fixedRuns[entry.Name] = done;
        }

        if (done.Outcome != CoreRunOutcome.Stopped)
        {
            return false;
        }

        bool hit = false;
        for (int i = 0; i < results.Count; i++)
        {
            ObligationResult current = results[i];
            if (!current.Proved && current.Counterexample is null && Verifier.IsNamedOrLifted(current.Obligation.Function, only)
                && SameStop(current.Obligation, done.Stop, done.TextIndexPromise))
            {
                results[i] = Broke(current, new Counterexample(entry.Name, [], done.Stop) { FixedCall = true, Called = "main()" });
                hit = true;
            }
        }

        return hit;
    }

    private const long MostErrorWork = 1_000_000;

    private const long MostFileErrorWork = 50_000_000;

    private const long ErrorRunWork = 1_000;

    private const long ErrorPlaceWork = 500;

    private const string NoRealError = "the prover found a case that needs a JsonError, but no error that 'from_json' or 'to_json' really gave made it happen, so it is not reported as broken";

    private const string SomeErrorsTried = "the prover found a case that needs a JsonError, and Agni tried it with some errors that 'from_json' or 'to_json' really gave, but not with all of them, because that would take too long; none made it happen, so it is not reported as broken";

    private readonly Dictionary<(ObligationKind Kind, int At, string Helper, string Function), long> errorWork = [];

    private long fileErrorWork;

    private long work;

    private async Task<(Counterexample? Broken, string Note)> RunAsync(
        Obligation obligation, CoreFunction function, List<Generated> made, string shown, FillChoice choice, CancellationToken cancellationToken)
    {
        if (!made.Any(RealErrors.Holds))
        {
            return await RunOneAsync(obligation, function, made, shown, choice, cancellationToken).ConfigureAwait(false);
        }

        RealErrors errors = await RealErrors.ForAsync(program, cancellationToken).ConfigureAwait(false);
        int before = runs;
        int tried = 0;
        int places = made.Sum(RealErrors.Count);
        var key = (obligation.Kind, obligation.Span.Start, obligation.Helper ?? string.Empty, function.Name);
        long spent = errorWork.GetValueOrDefault(key);
        foreach (List<Generated> real in errors.InPlaceOf(made))
        {
            if (tried > 0 && (spent >= MostErrorWork || fileErrorWork >= MostFileErrorWork))
            {
                errorWork[key] = spent;
                return (null, SomeErrorsTried);
            }

            tried++;
            runs = before;
            work = ErrorRunWork + (places * ErrorPlaceWork);
            int stops = invariantStops.Count;
            string text = string.Join(", ", obligation.Inputs.SelectMany((input, i) => Listed(function, input, real[i])).Select(static listed => listed.Name + " = " + listed.Text));
            (Counterexample? Broken, string Note) outcome = await RunOneAsync(obligation, function, real, text, choice, cancellationToken).ConfigureAwait(false);
            if (outcome.Broken is not null)
            {
                return outcome;
            }

            if (tried > 1 && invariantStops.Count > stops)
            {
                invariantStops.RemoveRange(stops, invariantStops.Count - stops);
            }

            spent += work;
            fileErrorWork += work;
        }

        errorWork[key] = spent;
        return (null, NoRealError);
    }

    private async Task<(Counterexample? Broken, string Note)> RunOneAsync(
        Obligation obligation, CoreFunction function, List<Generated> made, string shown, FillChoice choice, CancellationToken cancellationToken)
    {
        if (choice.Variant == 0 && ++runs > Counterexamples.MostReplays)
        {
            return (null, "the candidate inputs " + shown + " were not run, because the limit of " + Counterexamples.MostReplays + " runs for this file was reached");
        }

        var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
        object[] values = [.. made.Select(static m => m.Value!)];
        if (await RuleNoteAsync(obligation, function, made, cancellationToken).ConfigureAwait(false) is { } ruleNote)
        {
            return (null, ruleNote);
        }

        foreach (object value in values)
        {
            if (await KeeperInputs.BrokenAsync(program, value, limits, 0, cancellationToken).ConfigureAwait(false) is { } keeperRule)
            {
                return (null, "the candidate inputs " + shown + " make a keeper that breaks " + keeperRule + ", so no visit could start with it and it is not reported as broken");
            }
        }

        foreach (CorePromise promise in function.Promises.Concat(function.InheritedPromises).Where(static p => p.Kind == CorePromiseKind.Requires))
        {
            CoreRunResult check = await CoreInterpreter.CallAsync(program, promise.Helper, function.InheritedPromises.Contains(promise) ? KeeperInputs.CopyAll(values)[1..] : KeeperInputs.CopyAll(values), TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
            work += check.Steps;
            if (check.Outcome == CoreRunOutcome.PackageCall)
            {
                return (null, "the candidate inputs " + shown + " were not run, because checking '" + promise.Text + "' calls package code the checker does not run");
            }

            if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
            {
                string requirementStop = (check.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
                if (obligation.Check is { IsRangeFit: true } && check.Outcome == CoreRunOutcome.Stopped
                    && SameStop(obligation, requirementStop, check.TextIndexPromise))
                {
                    Generated[] writtenRequirement = SavedTest.Written(program, function, [.. made]);
                    CounterexampleInput[] requirementInputs = [.. obligation.Inputs.SelectMany((input, i) => Listed(function, input, writtenRequirement[i]))];
                    return (new Counterexample(function.Name, requirementInputs, requirementStop), string.Empty);
                }

                return (null, "the candidate inputs " + shown + " do not meet '" + promise.Text + "', so they are not reported as broken");
            }
        }

        if (choice.Variant != 0 && ++runs > Counterexamples.MostReplays)
        {
            runs--;
            choice.LimitHit = true;
            return (null, "the candidate inputs " + shown + " were not run, because the limit of " + Counterexamples.MostReplays + " runs for this file was reached");
        }

        choice.Ran = true;
        if (obligation.Kind == ObligationKind.Twin && TwinPromises.SimpleOf(program, function) is { } simple)
        {
            if (TwinReplay.Unsupported(simple, reach) is not null || function.IsAsync || function.IsSequence != simple.IsSequence || reach.Reaches(function.Name))
            {
                return (null, "the two functions could not be compared safely");
            }

            if (!TwinReplay.SupportsReturnEquality(program, function)
                || function.Parameters.Any(p => p.Kind == CoreLocalKind.MutParameter && !TwinReplay.SupportsEquality(program, p.Type)))
            {
                return (null, TwinReplay.UnsupportedEquality);
            }

            TwinRun pair = await TwinReplay.CompareAsync(program, function, simple, values, limits, cancellationToken).ConfigureAwait(false);
            shared.Made += 2;
            work += pair.Steps;
            Generated[] writtenTwin = SavedTest.Written(program, function, [.. made]);
            CounterexampleInput[] twinInputs = [.. function.Parameters.Select((p, i) => new CounterexampleInput(Shown(function, p), made[i].Text) { Source = writtenTwin[i].Source, Binding = writtenTwin[i].Binding })];
            return pair.Difference is { } difference
                ? (new Counterexample(function.Name, twinInputs, difference)
                {
                    TwinBody = SavedTest.TwinBody(program, function, simple, [.. made], difference),
                    TwinStopKey = pair.StopKey,
                }, string.Empty)
                : (null, "both versions were run with " + shown + (pair.Compared ? " and agreed" : " but could not both finish"));
        }

        CoreRunResult run = await RunCandidateAsync(program, function, KeeperInputs.CopyAll(values), limits, cancellationToken).ConfigureAwait(false);
        work += run.Steps;
        string stop = (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
        Generated[] writtenInputs = SavedTest.Written(program, function, [.. made]);
        CounterexampleInput[] inputs = [.. obligation.Inputs.SelectMany((input, i) => Listed(function, input, writtenInputs[i]))];
        if (run.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, stop, run.TextIndexPromise))
        {
            return (new Counterexample(function.Name, inputs, stop), string.Empty);
        }

        if (run.Outcome == CoreRunOutcome.Stopped && PassOver(obligation, choice.Relying) is { } passOver && !function.IsSequence && ++runs <= Counterexamples.MostReplays)
        {
            CoreRunResult alone = await RunCandidateAsync(program, function, KeeperInputs.CopyAll(values), limits with { PassOverLines = passOver }, cancellationToken).ConfigureAwait(false);
            work += alone.Steps;
            string own = (alone.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            if (alone.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, own, alone.TextIndexPromise))
            {
                return (new Counterexample(function.Name, inputs, own) { OnItsOwn = true, Note = OwnNote(obligation, stop) }, string.Empty);
            }
        }

        if (run.Outcome == CoreRunOutcome.Stopped)
        {
            invariantStops.Add(new InvariantStop(function, values, inputs, stop) { TextIndexPromise = run.TextIndexPromise });
        }

        return (null, Ran("the candidate inputs " + shown + " were run", run.Outcome, stop));
    }

    private async Task<(Counterexample? Broken, string Note)> TestAsync(Obligation obligation, string name, bool relying, CancellationToken cancellationToken)
    {
        if (program.FindTest(name) is not { } test)
        {
            return (null, "its test could not be found to run it");
        }

        ((CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) done, string? notRun) = await RunTestAsync(test, cancellationToken).ConfigureAwait(false);
        if (notRun is not null)
        {
            return (null, notRun);
        }

        if (done.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, done.Stop, done.TextIndexPromise))
        {
            return (new Counterexample(obligation.Function, [], done.Stop) { Test = name }, string.Empty);
        }

        if (done.Outcome == CoreRunOutcome.Stopped && PassOver(obligation, relying) is { } passOver && !test.IsAsync && ++runs <= Counterexamples.MostReplays)
        {
            var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget, PassOverLines = passOver };
            CoreRunResult alone = await CoreInterpreter.RunTestAsync(program, test.Name, TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
            string own = (alone.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            if (alone.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, own, alone.TextIndexPromise))
            {
                return (new Counterexample(obligation.Function, [], own) { Test = name, OnItsOwn = true, Note = OwnNote(obligation, done.Stop) }, string.Empty);
            }
        }

        return (null, Ran("the test was run", done.Outcome, done.Stop));
    }

    private async Task<((CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) Done, string? NotRun)> RunTestAsync(CoreFunction test, CancellationToken cancellationToken)
    {
        if (test.IsAsync && !reach.UsesDatabase(test))
        {
            return (default, "the test was not run, because running an async test to check it is not built yet");
        }

        if (reach.ReachesFromTest(test))
        {
            return (default, "the test was not run, because " + reach.WhyFromTest(test));
        }

        if (testRuns.TryGetValue(test.Name, out (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) done))
        {
            NoteStop(done, new InvariantStop(null, [], [], done.Stop) { Test = test.Name, TextIndexPromise = done.TextIndexPromise });
            return (done, null);
        }

        if (++runs > Counterexamples.MostReplays)
        {
            return (default, "the test was not run, because the limit of " + Counterexamples.MostReplays + " runs for this file was reached");
        }

        var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
        CoreRunResult run = await CoreInterpreter.RunTestAsync(program, test.Name, TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
        shared.Made++;
        done = (run.Outcome, (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim(), run.TextIndexPromise);
        testRuns[test.Name] = done;
        NoteStop(done, new InvariantStop(null, [], [], done.Stop) { Test = test.Name, TextIndexPromise = done.TextIndexPromise });

        return (done, null);
    }

    private void NoteStop((CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) done, InvariantStop stop)
    {
        if (done.Outcome == CoreRunOutcome.Stopped
            && !invariantStops.Exists(s => ReferenceEquals(s.Function, stop.Function)
                && string.Equals(s.Test, stop.Test, StringComparison.Ordinal)
                && string.Equals(s.Called, stop.Called, StringComparison.Ordinal)
                && string.Equals(s.Stop, stop.Stop, StringComparison.Ordinal)
                && string.Equals(s.TextIndexPromise, stop.TextIndexPromise, StringComparison.Ordinal)))
        {
            invariantStops.Add(stop);
        }
    }

    private async Task<(Counterexample? Broken, string Note)> FixedAsync(Obligation obligation, CoreFunction function, bool relying, CancellationToken cancellationToken)
    {
        string called = function.Name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal) ? program.ShownName(function.Name) : function.Name + "()";
        if (!ValueMaker.HasExamples(function))
        {
            return (null, called + " was not run, because the function works for any type");
        }

        if (reach.Reaches(function.Name))
        {
            return (null, called + " was not run, because " + reach.Why(function.Name));
        }

        if (function.IsSequence)
        {
            called += ".to_list()";
        }

        if (!fixedRuns.TryGetValue(function.Name, out (CoreRunOutcome Outcome, string Stop, string? TextIndexPromise) done))
        {
            if (++runs > Counterexamples.MostReplays)
            {
                return (null, called + " was not run, because the limit of " + Counterexamples.MostReplays + " runs for this file was reached");
            }

            var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
            CoreRunResult run = await RunCandidateAsync(program, function, [], limits, cancellationToken).ConfigureAwait(false);
            shared.Made++;
            done = (run.Outcome, (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim(), run.TextIndexPromise);
            fixedRuns[function.Name] = done;
        }

        NoteStop(done, new InvariantStop(function, [], [], done.Stop) { Called = called, TextIndexPromise = done.TextIndexPromise });

        if (done.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, done.Stop, done.TextIndexPromise))
        {
            return (new Counterexample(function.Name, [], done.Stop) { FixedCall = true, Called = called }, string.Empty);
        }

        if (done.Outcome == CoreRunOutcome.Stopped && PassOver(obligation, relying) is { } passOver && ++runs <= Counterexamples.MostReplays)
        {
            var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget, PassOverLines = passOver };
            CoreRunResult alone = await RunCandidateAsync(program, function, [], limits, cancellationToken).ConfigureAwait(false);
            string own = (alone.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            if (alone.Outcome == CoreRunOutcome.Stopped && SameStop(obligation, own, alone.TextIndexPromise))
            {
                return (new Counterexample(function.Name, [], own) { FixedCall = true, Called = called, OnItsOwn = true, Note = OwnNote(obligation, done.Stop) }, string.Empty);
            }
        }

        return (null, Ran(called + " was run", done.Outcome, done.Stop));
    }

    private static string OwnNote(Obligation obligation, string stop)
    {
        PromiseLean first = obligation.Leans.FirstOrDefault(l => stop.Contains(l.Text, StringComparison.Ordinal)) ?? obligation.Leans[0];
        return "when the program runs it stops first at '" + first.Text + "', which this line leans on; this line is false on its own for these inputs";
    }

    private static HashSet<string>? PassOver(Obligation obligation, bool relying) =>
        relying && obligation.Kind is ObligationKind.Ensures or ObligationKind.Requires && obligation.Leans.Count > 0
            ? new HashSet<string>(obligation.Leans.Select(static l => l.Helper), StringComparer.Ordinal)
            : null;

    private static string Ran(string run, CoreRunOutcome outcome, string stop) => outcome switch
    {
        CoreRunOutcome.Finished => run + " and it finished without breaking it, so it is not reported as broken",
        CoreRunOutcome.Stopped => run + " and it stopped for another reason: " + stop + ", so it is not reported as broken",
        CoreRunOutcome.OutOfSteps => run + " and it did not finish within " + Counterexamples.StepBudget.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " steps, so it is not reported as broken",
        CoreRunOutcome.PackageCall => run + ", but it calls package code the checker does not run, so it is not reported as broken",
        _ => run + " and its calls nested too deep, so it is not reported as broken",
    };

    private const string SequenceReplayName = "$replay_sequence";

    private static async Task<CoreRunResult> RunCandidateAsync(
        CoreProgram program, CoreFunction function, object[] values, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        CoreRunResult run = await (function.IsSequence
            ? CoreInterpreter.CallAsync(WithSequenceReplay(program, function), SequenceReplayName, values, TextWriter.Null, limits, cancellationToken)
            : CoreInterpreter.CallAsync(program, function.Name, values, TextWriter.Null, limits, cancellationToken)).ConfigureAwait(false);
        return run is { Outcome: CoreRunOutcome.Finished, Value: long code } && !CheckedProgram.IsExitCode(code) && string.Equals(program.Main?.Name, function.Name, StringComparison.Ordinal)
            ? run with { Outcome = CoreRunOutcome.Stopped, StopMessage = ExitCodeStop(program, function, code) }
            : run;
    }

    private static string ExitCodeStop(CoreProgram program, CoreFunction main, long code) =>
        ProgramStop.Format(StopKind.ExitCodeOutOfRange, program.Locate(main.NameSpan), CheckedProgram.ExitCodeDetails(code, main.Name));

    private static CoreProgram WithSequenceReplay(CoreProgram program, CoreFunction function)
    {
        var call = new CoreCall(function.Name, [.. function.Parameters.Select(p => new CoreRead(p, p.Span))], function.ReturnType, function.Span);
        var consume = new CoreSequenceLoop(0, call, null, [], [], function.Span);
        var wrapper = new CoreFunction(SequenceReplayName, CoreFunctionKind.Function, false, function.Parameters,
            CoreType.Nothing, function.Locals, [consume], function.Span, function.NameSpan)
        {
            EntryChecks = [.. function.EntryChecks, .. function.SequenceEntryChecks],
        };
        return program with { Functions = [.. program.Functions, wrapper] };
    }

    private const string ExitCodePhrase = "exit code out of range";

    private bool SameStop(Obligation obligation, string stop, string? textIndexPromise)
    {
        string at = " at " + program.Locate(obligation.Span);
        if (obligation.Kind == ObligationKind.Overflow)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), Counterexamples.OverflowPhrase, StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.DivisorNotZero)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), Counterexamples.DivisionPhrase, StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.ShiftCount)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), Counterexamples.ShiftPhrase, StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.RoundFits)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), Counterexamples.RoundPhrase, StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.TextInRange)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop),
                obligation.Operation is { Operation: CoreOperation.TextSplit or CoreOperation.TextReplace } ? Counterexamples.EmptyTextPhrase : Counterexamples.TextIndexPhrase,
                StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.ListInRange)
        {
            return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), Counterexamples.ListIndexPhrase, StringComparison.Ordinal);
        }

        if (obligation.Check is not { } check)
        {
            return false;
        }

        if (obligation.Kind == ObligationKind.KeeperInvariant)
        {
            string details = check.Kind == CoreCheckKind.KeeperMade
                ? KeeperChecks.MadeDetails(check.Promiser, check.Description)
                : KeeperChecks.VisitDetails(check.Promiser, check.Description);
            return string.Equals(ProgramStop.Format(StopKind.InvariantBroken, program.Locate(check.Span), details).Trim(), stop, StringComparison.Ordinal);
        }

        if (obligation.Kind == ObligationKind.InnerCheck)
        {
            if (check.IsExitCode)
            {
                return stop.EndsWith(at, StringComparison.Ordinal) && string.Equals(StopReason.Key(stop), ExitCodePhrase, StringComparison.Ordinal);
            }

            if (check.IsRangeFit)
            {
                return string.Equals(ProgramStop.Format(StopKind.RangeRuleBroken, program.Locate(check.Span),
                    RangeChecks.RuleDetails(check.Promiser, check.Description)).Trim(), stop, StringComparison.Ordinal);
            }

            if (check.Kind == CoreCheckKind.Present)
            {
                return string.Equals(ProgramStop.Format(StopKind.AbsentValue, program.Locate(check.Span), string.Empty).Trim(), stop, StringComparison.Ordinal);
            }

            if (check.Kind == CoreCheckKind.Failed)
            {
                return stop.EndsWith(at, StringComparison.Ordinal) && stop.StartsWith(ProgramStop.Prefix + "unwrapped a failure", StringComparison.Ordinal);
            }

            return check.Kind == CoreCheckKind.Assert
                && string.Equals(ProgramStop.Format(StopKind.AssertFailed, program.Locate(check.Span), check.Description).Trim(), stop, StringComparison.Ordinal);
        }

        if (obligation.Kind is ObligationKind.Requires or ObligationKind.Ensures && OwnPromiseStop(obligation.Helper, stop, textIndexPromise))
        {
            return true;
        }

        string promiser = program.ShownName(check.Promiser);
        string expected = obligation.Kind == ObligationKind.Requires
            ? ProgramStop.Format(StopKind.RequiresBroken, program.Locate(check.Span), PromiseChecks.RequiresDetails(promiser, check.Description))
            : ProgramStop.Format(StopKind.EnsuresBroken, program.Locate(check.Span), PromiseChecks.EnsuresDetails(promiser, check.Description));
        return string.Equals(expected.Trim(), stop, StringComparison.Ordinal);
    }

    private async Task<(string Rule, string Where)?> BreaksRangeAsync(
        object? value, CoreRangeShape? shape, string where, int depth, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        if (depth > MostRangeDepth)
        {
            return null;
        }

        if (shape?.Range is { } name && await BreaksRuleAsync(name, value, limits, cancellationToken).ConfigureAwait(false) is { } rule)
        {
            return (rule, where);
        }

        IReadOnlyList<object?> held = value switch
        {
            CoreDataValue record => record.Fields,
            CoreKeeperValue keeper => keeper.Fields,
            _ => [],
        };
        CoreDataType? type = value switch
        {
            CoreDataValue record => program.FindDataType(record.Type),
            CoreKeeperValue keeper => program.FindDataType(keeper.Type),
            _ => null,
        };
        if (type is not null && (value is CoreDataValue data ? type.FindCase(data.Case) : type.Cases[0]) is { } made)
        {
            for (int i = 0; i < held.Count && i < made.Fields.Count; i++)
            {
                CoreField field = made.Fields[i];
                string inside = !type.IsChoice ? "field " + field.Name + " of " + where
                    : type.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result ? "the value inside " + made.Name + " of " + where
                    : "field " + field.Name + " of case " + made.Name + " of " + where;
                if (await BreaksRangeAsync(held[i], ValueMaker.ShapeOf(type, made, i, shape), inside, depth + 1, limits, cancellationToken).ConfigureAwait(false) is { } broken)
                {
                    return broken;
                }
            }
        }
        else if (value is System.Collections.Immutable.ImmutableList<object?> items)
        {
            foreach (object? item in items)
            {
                if (await BreaksRangeAsync(item, shape?.Argument(0), "an item of " + where, depth + 1, limits, cancellationToken).ConfigureAwait(false) is { } broken)
                {
                    return broken;
                }
            }
        }
        else if (CoreValues.SetItems(value) is { } members)
        {
            foreach (object? item in members)
            {
                if (await BreaksRangeAsync(item, shape?.Argument(0), "an item of " + where, depth + 1, limits, cancellationToken).ConfigureAwait(false) is { } broken)
                {
                    return broken;
                }
            }
        }

        if (CoreValues.MapEntries(value) is { } entries)
        {
            foreach (KeyValuePair<object, object?> entry in entries)
            {
                if (await BreaksRangeAsync(entry.Key, shape?.Argument(0), "a key of " + where, depth + 1, limits, cancellationToken).ConfigureAwait(false) is { } key)
                {
                    return key;
                }

                if (await BreaksRangeAsync(entry.Value, shape?.Argument(1), "a value of " + where, depth + 1, limits, cancellationToken).ConfigureAwait(false) is { } kept)
                {
                    return kept;
                }
            }
        }

        return null;
    }

    private const string Unchecked = "\u0001";

    private async Task<string?> BreaksRuleAsync(string name, object? value, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        int steps = 0;
        for (CoreRangeType? range = program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal));
            range is not null && steps < MostRangeParents;
            range = range.Parent is { } parent ? program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, parent, StringComparison.Ordinal)) : null, steps++)
        {
            CoreRunResult check = await CoreInterpreter.CallAsync(program, range.Helper, [value!], TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
            if (check.Outcome == CoreRunOutcome.PackageCall)
            {
                return Unchecked + range.Name + " (" + range.Rule + ")";
            }

            if (check.Outcome != CoreRunOutcome.Finished || check.Value is not true)
            {
                return range.Name + " (" + range.Rule + ")";
            }
        }

        return null;
    }

    private IEnumerable<CounterexampleInput> Listed(CoreFunction function, ParameterInput input, Generated made)
    {
        string name = Shown(function, input.Parameter);
        if (made.Value is CoreKeeperValue && input.Shape is DataInput { Data: { IsKeeper: true, Cases: [CoreCase fields, ..] } } && fields.Fields.Count == made.Parts.Count)
        {
            return fields.Fields.Select((field, i) => new CounterexampleInput(name + "." + field.Name, made.Parts[i].Text) { Source = SavedTest.PartSource(program, function, made.Parts[i]) });
        }

        return [new CounterexampleInput(name, made.Text) { Source = made.Source, Binding = made.Binding }];
    }

    private static string Shown(CoreFunction function, CoreLocal parameter) =>
        string.Equals(parameter.Name, SavedTest.SelfName, StringComparison.Ordinal) ? SavedTest.ReceiverName(function) : parameter.Name;
}
