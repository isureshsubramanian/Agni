using Agni.Core;
using Agni.Obligations;
using Agni.Runtime;

namespace Agni.Fallbacks;

internal sealed record InvariantStop(CoreFunction? Function, object[] Values, CounterexampleInput[] Inputs, string Stop)
{
    public string? Test { get; init; }

    public string? Called { get; init; }

    public string? TextIndexPromise { get; init; }
}

internal sealed partial class Replay
{
    private const string KeptMark = " (after a time round the loop)";

    private readonly List<InvariantStop> invariantStops = [];

    public async Task<IReadOnlyList<LoopVerdict>> BreakInvariantsAsync(IReadOnlyList<LoopVerdict> loops, CancellationToken cancellationToken)
    {
        foreach (LoopVerdict loop in loops)
        {
            if (loop.Promise.IsInvariant && !loop.Proved && !loop.IsBroken && TestName(loop.Function) is { } name && program.FindTest(name) is { } test)
            {
                _ = await RunTestAsync(test, cancellationToken).ConfigureAwait(false);
            }
        }

        if (invariantStops.Count == 0)
        {
            return loops;
        }

        List<LoopVerdict>? changed = null;
        for (int i = 0; i < loops.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoopVerdict loop = loops[i];
            if (!loop.Promise.IsInvariant || loop.Proved || loop.IsBroken
                || (TestName(loop.Function) is { } testName ? program.FindTest(testName) : program.FindFunction(loop.Function)) is not { } owner
                || FindCheck(owner.Body, loop.Promise) is not { } check)
            {
                continue;
            }

            string expected = StopOf(check, check.Description);
            InvariantStop? found = invariantStops.FirstOrDefault(s => string.Equals(s.Stop, expected, StringComparison.Ordinal))
                ?? invariantStops.FirstOrDefault(s => OwnPromiseStop(loop.Promise.Helper, s.Stop, s.TextIndexPromise));
            if (found is null)
            {
                continue;
            }

            LoopFailure failure = await WhenAsync(owner, check, found, cancellationToken).ConfigureAwait(false);
            string with = found.Test is { } test ? "when " + LoopVerdicts.TestCaller(test) + " is run"
                : found.Called is { } called ? "when " + called + " is run"
                : string.Equals(found.Function!.Name, loop.Function, StringComparison.Ordinal)
                ? "when run with " + string.Join(", ", found.Inputs.Select(static n => n.Name + " = " + n.Text))
                : "when " + program.ShownName(found.Function.Name) + " is run with " + string.Join(", ", found.Inputs.Select(static n => n.Name + " = " + n.Text));
            string reason = (failure == LoopFailure.Kept ? "is not kept " : "fails at the start ") + with;
            changed ??= [.. loops];
            changed[i] = loop with
            {
                Failure = failure,
                Reason = reason,
                Counterexample = found.Test is { } ran ? new Counterexample(loop.Function, [], found.Stop) { Test = ran }
                    : found.Called is { } fixedCall ? new Counterexample(found.Function!.Name, [], found.Stop) { FixedCall = true, Called = fixedCall }
                    : new Counterexample(found.Function!.Name, found.Inputs, found.Stop),
            };
        }

        return changed is null ? loops : changed;
    }

    private bool OwnPromiseStop(string? helper, string stop, string? textIndexPromise) =>
        helper is not null && (string.Equals(helper, textIndexPromise, StringComparison.Ordinal) || OwnShiftStop(helper, stop));

    private bool OwnShiftStop(string? helper, string stop)
    {
        if (helper is null || !MathsShiftPlaces.Has(helper) || program.FindFunction(helper) is not { } function)
        {
            return false;
        }

        string head = ProgramStop.Prefix + CheckedProgram.BitsLostDetails(MathsShiftPlaces.Where(program, helper)) + " at ";
        if (!stop.StartsWith(head, StringComparison.Ordinal))
        {
            return false;
        }

        string where = stop[head.Length..];
        for (int offset = function.Span.Start; offset < function.Span.End; offset++)
        {
            if (string.Equals(program.Locate(new Agni.Diagnostics.TextSpan(offset, 0)).ToString(), where, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? TestName(string caller) =>
        caller.StartsWith("test \"", StringComparison.Ordinal) && caller.EndsWith('"') && caller.Length > 7 ? caller[6..^1] : null;

    private string StopOf(CoreCheck check, string description) =>
        ProgramStop.Format(StopKind.InvariantBroken, program.Locate(check.Span), PromiseChecks.InvariantDetails(check.Promiser, description)).Trim();

    private async Task<LoopFailure> WhenAsync(CoreFunction owner, CoreCheck check, InvariantStop found, CancellationToken cancellationToken)
    {
        if (!string.Equals(found.Stop, StopOf(check, check.Description), StringComparison.Ordinal))
        {
            CoreRunResult once = await RunCopyAsync(owner, owner with { Body = StartOnly(owner.Body, check) }, found, cancellationToken).ConfigureAwait(false);
            string first = (once.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
            return once.Outcome == CoreRunOutcome.Stopped
                && (found.TextIndexPromise is { } helper
                    ? string.Equals(helper, once.TextIndexPromise, StringComparison.Ordinal)
                    : string.Equals(first, found.Stop, StringComparison.Ordinal))
                ? LoopFailure.Start
                : LoopFailure.Kept;
        }

        CoreCheck kept = check with { Description = check.Description + KeptMark };
        CoreRunResult run = await RunCopyAsync(owner, owner with { Body = Mark(owner.Body, check, kept) }, found, cancellationToken).ConfigureAwait(false);
        string stop = (run.StopMessage ?? string.Empty).ReplaceLineEndings("\n").Trim();
        return run.Outcome == CoreRunOutcome.Stopped && string.Equals(stop, StopOf(check, kept.Description), StringComparison.Ordinal)
            ? LoopFailure.Kept
            : LoopFailure.Start;
    }

    private async Task<CoreRunResult> RunCopyAsync(CoreFunction owner, CoreFunction marked, InvariantStop found, CancellationToken cancellationToken)
    {
        CoreProgram copy = program with
        {
            Functions = [.. program.Functions.Select(f => ReferenceEquals(f, owner) ? marked : f)],
            Tests = [.. program.Tests.Select(t => ReferenceEquals(t, owner) ? marked : t)],
        };
        var limits = new CoreRunLimits { StepBudget = Counterexamples.StepBudget };
        return found.Test is { } test
            ? await CoreInterpreter.RunTestAsync(copy, test, TextWriter.Null, limits, cancellationToken).ConfigureAwait(false)
            : await RunCandidateAsync(copy, copy.FindFunction(found.Function!.Name)!, KeeperInputs.CopyAll(found.Values), limits, cancellationToken).ConfigureAwait(false);
    }

    private static List<CoreStatement> StartOnly(IReadOnlyList<CoreStatement> statements, CoreCheck check) =>
        [.. statements.Select(s => s switch
        {
            CoreIf choice => choice with { Then = StartOnly(choice.Then, check), Else = StartOnly(choice.Else, check) },
            CoreSequenceLoop loop when loop.Before.Any(b => ReferenceEquals(b, check)) =>
                new CoreLoop(loop.Id, [new CoreDo(loop.Source, loop.Source.Span), .. loop.Before],
                    new CoreConstant(CoreType.Bool, false, loop.Span), [], [], loop.Span),
            CoreSequenceLoop loop => loop with { Before = StartOnly(loop.Before, check), Body = StartOnly(loop.Body, check) },
            CoreLoop loop when loop.Before.Any(b => ReferenceEquals(b, check)) => loop with { Condition = new CoreConstant(CoreType.Bool, false, loop.Condition.Span) },
            CoreLoop loop => loop with { Before = StartOnly(loop.Before, check), Body = StartOnly(loop.Body, check), Next = StartOnly(loop.Next, check) },
            _ => s,
        })];

    private static CoreCheck? FindCheck(IReadOnlyList<CoreStatement> statements, CoreLoopPromise promise)
    {
        foreach (CoreStatement statement in statements)
        {
            CoreCheck? found = statement switch
            {
                CoreIf choice => FindCheck(choice.Then, promise) ?? FindCheck(choice.Else, promise),
                CoreSequenceLoop loop => AtHead(loop.Before, promise) ?? FindCheck(loop.Before, promise) ?? FindCheck(loop.Body, promise),
                CoreLoop loop => AtHead(loop.Before, promise) ?? FindCheck(loop.Before, promise) ?? FindCheck(loop.Body, promise) ?? FindCheck(loop.Next, promise),
                _ => null,
            };
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static CoreCheck? AtHead(IReadOnlyList<CoreStatement> before, CoreLoopPromise promise) =>
        before.OfType<CoreCheck>().FirstOrDefault(c => c.Kind == CoreCheckKind.Invariant && c.Span == promise.Span
            && string.Equals(c.Description, promise.Text, StringComparison.Ordinal));

    private static List<CoreStatement> Mark(IReadOnlyList<CoreStatement> statements, CoreCheck check, CoreCheck kept) =>
        [.. statements.Select(s => s switch
        {
            CoreIf choice => choice with { Then = Mark(choice.Then, check, kept), Else = Mark(choice.Else, check, kept) },
            CoreSequenceLoop loop => loop with
            {
                Before = Mark(loop.Before, check, kept),
                Body = loop.Before.Any(b => ReferenceEquals(b, check))
                    ? [.. MarkContinues(loop.Body, loop.Id, kept), kept]
                    : Mark(loop.Body, check, kept),
            },
            CoreLoop loop => loop with
            {
                Before = Mark(loop.Before, check, kept),
                Body = Mark(loop.Body, check, kept),
                Next = loop.Before.Any(b => ReferenceEquals(b, check)) ? [.. Mark(loop.Next, check, kept), kept] : Mark(loop.Next, check, kept),
            },
            _ => s,
        })];

    private static IEnumerable<CoreStatement> MarkContinues(IReadOnlyList<CoreStatement> statements, int loop, CoreCheck kept)
    {
        foreach (CoreStatement statement in statements)
        {
            if (statement is CoreJump { Kind: CoreJumpKind.Continue } jump && jump.Loop == loop)
            {
                yield return kept;
            }

            yield return statement is CoreIf choice
                ? choice with { Then = [.. MarkContinues(choice.Then, loop, kept)], Else = [.. MarkContinues(choice.Else, loop, kept)] }
                : statement;
        }
    }
}
