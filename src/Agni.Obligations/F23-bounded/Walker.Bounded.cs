using System.Collections.Immutable;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal abstract record WalkFrame : Frame;

internal sealed record RoundTestFrame(CoreLoop Loop, int Round) : WalkFrame;

internal sealed record RoundEndFrame(CoreLoop Loop, int Round) : WalkFrame;

internal sealed record BodyDoneFrame : WalkFrame;

internal sealed record HintGoal(int Hint, Obligation Obligation);

internal sealed class BoundedTally
{
    public const int MostFollowedCalls = 200;

    public bool LoopCut { get; set; }

    public bool RecursionCut { get; set; }

    public int FollowedCalls { get; set; }
}

internal sealed record WalkMode
{
    public static WalkMode Plain { get; } = new();

    public int Bound { get; init; }

    public int Depth { get; init; }

    public bool SkipTwins { get; init; }

    public int? TwinListLength { get; init; }

    public bool Nested { get; init; }

    public IReadOnlyList<RangeHint> Hints { get; init; } = [];

    public bool CheckHints { get; init; }

    public IReadOnlySet<CoreStatement> NamedLets { get; init; } = new HashSet<CoreStatement>(ReferenceEqualityComparer.Instance);

    public BoundedTally Tally { get; init; } = new();

    public IReadOnlySet<string> Dropped { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

internal sealed record ReturnedPath(ImmutableList<Formula> Facts, Sym? Value, ImmutableList<string> Limits, IReadOnlyList<Sym> Mutations);

internal sealed partial class Walker
{
    private const int MostSettledText = 40;

    private readonly Dictionary<CoreLoop, Dictionary<int, Sym>> entries = new(ReferenceEqualityComparer.Instance);

    private List<ReturnedPath>? returns;

    public WalkMode Mode { get; init; } = WalkMode.Plain;

    public List<HintGoal> HintGoals { get; } = [];

    public List<Obligation> Cutoffs { get; } = [];

    private Continuation? Step(WalkFrame frame, PathState path, Continuation next)
    {
        switch (frame)
        {
            case RoundTestFrame test:
                return Round(test, path, next.Tail);
            case RoundEndFrame end:
                return new Continuation(
                    new SequenceFrame(end.Loop.Next, 0),
                    new Continuation(new SequenceFrame(end.Loop.Before, 0), new Continuation(new RoundTestFrame(end.Loop, end.Round + 1), next.Tail)));
            default:
                Returned(null, path);
                return null;
        }
    }

    private static Continuation Unroll(CoreLoop loop, Continuation next) =>
        new(new SequenceFrame(loop.Before, 0), new Continuation(new RoundTestFrame(loop, 0), next));

    private Continuation? Round(RoundTestFrame test, PathState path, Continuation? rest)
    {
        while (rest is { Head: LoopExitFrame exit } && exit.Loop.Id == test.Loop.Id)
        {
            rest = rest.Tail;
        }

        Settle(test.Loop, path);
        Formula condition = Truth(test.Loop.Condition, null, path, promise: false);
        if (Logic.Value(condition) == false || path.Facts.Any(static f => f.Kind == FormulaKind.False))
        {
            return rest;
        }

        if (test.Round >= Mode.Bound)
        {
            if (Mode.Nested && !(readingTwin && Mode.TwinListLength is null))
            {
                Mode.Tally.LoopCut = true;
            }
            else
            {
                Cutoffs.Add(new Obligation(function.Name, ObligationKind.Ensures, null, null, test.Loop.Span, Formula.Negate(condition), path.Facts, null));
            }

            path.Assume(Formula.Negate(condition));
            return rest;
        }

        PathState inside = path.Copy();
        inside.Assume(condition);
        Run(inside, new Continuation(
            new SequenceFrame(test.Loop.Body, 0),
            new Continuation(new RoundEndFrame(test.Loop, test.Round), new Continuation(new LoopExitFrame(test.Loop), rest))));
        path.Assume(Formula.Negate(condition));
        return rest;
    }

    private void Settle(CoreLoop loop, PathState path)
    {
        if (!changedByLoop.TryGetValue(loop, out HashSet<int>? changed))
        {
            changed = CoreWalk.Changed(loop);
            changedByLoop.Add(loop, changed);
        }

        foreach (int index in changed.Order())
        {
            if (path.Locals.TryGetValue(index, out Sym? held) && held is IntSym { Term.Kind: not (TermKind.Name or TermKind.Number) } number
                && number.Term.Text.Length > MostSettledText)
            {
                Term named = Term.Name(names.Fresh(function.Locals[index].Name));
                path.Assume(Formula.Equal(named, number.Term));
                path.Locals = path.Locals.SetItem(index, new IntSym(named));
            }
        }
    }

    private void Returned(Sym? value, PathState path)
    {
        if (returns is not null)
        {
            returns.Add(new ReturnedPath(path.Facts, value, path.Limits, Mutations(path)));
        }

        CompareTwin(value, path);
        if (value is not null && !Mode.Nested && !Proving(path) && ExitCodeCheck.Of(program, function) is { } exit)
        {
            ExitCode(exit, AsTerm(value, path), path);
        }
    }

    private void FollowRecursion(CoreFunction callee, List<Sym> arguments, Sym result, bool changes, Formula fits, PathState path)
    {
        if (Mode.Bound == 0 || !facts.CallsItself(callee.Name))
        {
            return;
        }

        if (changes || UsesKeepers(callee) || callee.IsAsync || callee.IsSequence || callee.TypeParameters.Count > 0 || arguments.Count != callee.Parameters.Count || callee.Parameters.Any(static p => p.IsChangeable))
        {
            Mode.Tally.RecursionCut = true;
            return;
        }

        if (Mode.Depth >= Mode.Bound)
        {
            Mode.Tally.RecursionCut = true;
            path.Assume(Formula.False);
            return;
        }

        if (++Mode.Tally.FollowedCalls > BoundedTally.MostFollowedCalls)
        {
            throw new TooManyPaths();
        }

        var inner = new Walker(program, facts, callee) { Mode = Mode with { Depth = Mode.Depth + 1, Nested = true, Hints = [], CheckHints = false } };
        inner.names = names;
        inner.opaque = opaque;
        foreach ((string key, int id) in opaqueConstants)
        {
            inner.opaqueConstants[key] = id;
        }

        inner.returns = [];
        PathState start = PathState.Empty();
        for (int i = 0; i < callee.Parameters.Count; i++)
        {
            start.Locals = start.Locals.SetItem(callee.Parameters[i].Index, arguments[i]);
        }

        foreach (CorePromise promise in callee.Promises.Where(static p => p.Kind == CorePromiseKind.Requires))
        {
            start.Assume(inner.Inline(promise.Helper, arguments, start));
        }

        inner.Run(start, new Continuation(new SequenceFrame(callee.Body, 0), new Continuation(new BodyDoneFrame(), null)));
        opaque = inner.opaque;
        foreach ((string key, int id) in inner.opaqueConstants)
        {
            opaqueConstants[key] = id;
        }

        Formula any = Formula.False;
        foreach (ReturnedPath returned in inner.returns)
        {
            var parts = new List<Formula>(returned.Facts);
            if (returned.Value is not null && result is not NothingSym)
            {
                parts.Add(Same(returned.Value, result, path, identity: true));
            }

            foreach (string limit in returned.Limits)
            {
                path.Note(limit);
            }

            any = Formula.Either(any, Formula.AllOf(parts));
        }

        path.Assume(Formula.IfThen(fits, any));
    }

    private void CheckHintsAtEntry(CoreLoop loop, PathState path)
    {
        List<RangeHint> mine = [.. Mode.Hints.Where(h => ReferenceEquals(h.Loop, loop))];
        if (mine.Count == 0)
        {
            return;
        }

        var entry = new Dictionary<int, Sym>();
        foreach (int index in mine.SelectMany(static h => h.Locals).Distinct())
        {
            entry[index] = Read(function.Locals[index], null, path);
        }

        entries[loop] = entry;
        if (Mode.CheckHints)
        {
            foreach (RangeHint hint in mine)
            {
                HintGoals.Add(new HintGoal(hint.Id, HintObligation(loop, HintFormula(hint, entry, path), path)));
            }
        }
    }

    private void AssumeHints(CoreLoop loop, PathState path)
    {
        if (!entries.TryGetValue(loop, out Dictionary<int, Sym>? entry))
        {
            return;
        }

        foreach (RangeHint hint in Mode.Hints.Where(h => ReferenceEquals(h.Loop, loop)))
        {
            path.Assume(HintFormula(hint, entry, path));
        }
    }

    private void CheckHintsKept(CoreLoop loop, PathState path)
    {
        if (!Mode.CheckHints || !entries.TryGetValue(loop, out Dictionary<int, Sym>? entry))
        {
            return;
        }

        foreach (RangeHint hint in Mode.Hints.Where(h => ReferenceEquals(h.Loop, loop)))
        {
            HintGoals.Add(new HintGoal(hint.Id, HintObligation(loop, HintFormula(hint, entry, path), path)));
        }
    }

    private Obligation HintObligation(CoreLoop loop, Formula goal, PathState path) =>
        new(function.Name, ObligationKind.Ensures, null, null, loop.Span, goal, path.Facts, null);

    private Formula HintFormula(RangeHint hint, Dictionary<int, Sym> entry, PathState path)
    {
        Term? left = Side(hint.Left, entry, path);
        Term? right = Side(hint.Right, entry, path);
        if (left is null || right is null)
        {
            return Formula.Name(names.Fresh("p_hint"));
        }

        return hint.Strict ? Formula.Below(left, right) : Formula.AtMost(left, right);
    }

    private Term? Side(HintSide side, Dictionary<int, Sym> entry, PathState path) => side switch
    {
        HintConstant constant => Term.Number(constant.Value),
        HintEntry start => entry.TryGetValue(start.Local, out Sym? held) && held is IntSym number ? number.Term : null,
        HintLocal now => Read(function.Locals[now.Local], null, path) is IntSym number ? number.Term : null,
        _ => null,
    };
}
