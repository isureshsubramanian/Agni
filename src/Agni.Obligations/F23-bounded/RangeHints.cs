using System.Globalization;
using Agni.Core;

namespace Agni.Obligations;

public abstract record HintSide;

public sealed record HintLocal(int Local) : HintSide;

public sealed record HintEntry(int Local) : HintSide;

public sealed record HintConstant(long Value) : HintSide;

public sealed record RangeHint(int Id, CoreLoop Loop, HintSide Left, bool Strict, HintSide Right)
{
    public IEnumerable<int> Locals
    {
        get
        {
            foreach (HintSide side in (HintSide[])[Left, Right])
            {
                switch (side)
                {
                    case HintLocal local:
                        yield return local.Local;
                        break;
                    case HintEntry entry:
                        yield return entry.Local;
                        break;
                    default:
                        break;
                }
            }
        }
    }

    public string Describe(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Name(Left, function) + (Strict ? " < " : " <= ") + Name(Right, function);
    }

    private static string Name(HintSide side, CoreFunction function) => side switch
    {
        HintLocal local => function.Locals[local.Local].Name,
        HintEntry entry => function.Locals[entry.Local].Name + " before the loop",
        HintConstant constant => constant.Value.ToString(CultureInfo.InvariantCulture),
        _ => "?",
    };
}

public sealed record VerifiedHint(string Function, string Text);

public static class RangeHints
{
    public const int MostRounds = 6;

    public const int MostHintGoals = 1500;

    public const int MostLetGoals = 3000;

    public static IReadOnlyList<RangeHint> Candidates(CoreFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var hints = new List<RangeHint>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreLoop loop in CoreWalk.Statements(function.Body).OfType<CoreLoop>().Where(static l => l.Quantifier is null))
        {
            HashSet<int> changed = CoreWalk.Changed(loop);
            var numbers = changed.Where(i => IsNumber(function.Locals[i].Type)).Order().ToList();
            foreach (int local in numbers)
            {
                Add(hints, seen, loop, new HintEntry(local), strict: false, new HintLocal(local));
                Add(hints, seen, loop, new HintLocal(local), strict: false, new HintEntry(local));
            }

            foreach (CoreExpression part in CoreWalk.Within(loop.Condition))
            {
                if (part is not CorePrimitive { Operation: CoreOperation.Less or CoreOperation.LessEqual or CoreOperation.Greater or CoreOperation.GreaterEqual } compare
                    || compare.Arguments.Count != 2
                    || Side(compare.Arguments[0]) is not { } a
                    || Side(compare.Arguments[1]) is not { } b
                    || !(Changes(a, changed) || Changes(b, changed)))
                {
                    continue;
                }

                (HintSide low, HintSide high) = compare.Operation is CoreOperation.Less or CoreOperation.LessEqual ? (a, b) : (b, a);
                Add(hints, seen, loop, low, strict: false, high);
                Add(hints, seen, loop, low, strict: true, high);
                Add(hints, seen, loop, high, strict: false, low);
            }
        }

        return hints;
    }

    private static bool IsNumber(CoreType type) => type.Kind is CoreTypeKind.IntType or CoreTypeKind.Byte;

    private static bool Changes(HintSide side, HashSet<int> changed) => side is HintLocal local && changed.Contains(local.Local);

    private static HintSide? Side(CoreExpression expression) => expression switch
    {
        CoreRead read when IsNumber(read.Local.Type) => new HintLocal(read.Local.Index),
        CoreConstant { Value: long number } => new HintConstant(number),
        _ => null,
    };

    private static void Add(List<RangeHint> hints, HashSet<string> seen, CoreLoop loop, HintSide left, bool strict, HintSide right)
    {
        if (left == right)
        {
            return;
        }

        string key = loop.Id.ToString(CultureInfo.InvariantCulture) + "|" + left + (strict ? "<" : "<=") + right;
        if (seen.Add(key))
        {
            hints.Add(new RangeHint(hints.Count, loop, left, strict, right));
        }
    }

    public static ObligationSet Generate(CoreProgram program, int stepBudget, CancellationToken cancellationToken) =>
        Generate(program, stepBudget, null, cancellationToken);

    public static ObligationSet Generate(CoreProgram program, int stepBudget, List<VerifiedHint>? verified, CancellationToken cancellationToken) =>
        Generate(program, ProofEffort.Full with { StepBudget = stepBudget }, verified, cancellationToken);

    internal static ObligationSet Generate(CoreProgram program, ProofEffort effort, List<VerifiedHint>? verified, CancellationToken cancellationToken) =>
        Build(program, effort, verified, new HashSet<string>(StringComparer.Ordinal), null, cancellationToken);

    internal static ObligationSet Generate(CoreProgram program, ProofEffort effort, List<VerifiedHint>? verified, IReadOnlySet<string>? only, CancellationToken cancellationToken) =>
        Build(program, effort, verified, new HashSet<string>(StringComparer.Ordinal), WalkTargets(program, only, cancellationToken), cancellationToken);

    internal static ObligationSet Without(CoreProgram program, ProofEffort effort, IReadOnlySet<string> dropped, IReadOnlySet<string> only, CancellationToken cancellationToken) =>
        Build(program, effort, null, dropped, only, cancellationToken);

    private static HashSet<string>? WalkTargets(CoreProgram program, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        if (only is null)
        {
            return null;
        }

        CoreProgram viewed = ProofSteps.View(program);
        var facts = new ProgramFacts(viewed, cancellationToken);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreFunction function in viewed.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CoreWalk.IsPromiseHelper(function.Name) && !CoreDataNames.IsHelper(function.Name)
                && Verifier.IsNamedOrLifted(function.Name, only))
            {
                targets.Add(function.Name);
            }
        }

        foreach (CoreFunction test in viewed.Tests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string caller = LoopVerdicts.TestCaller(test.Name);
            if (only.Contains(test.Name) || only.Contains(caller))
            {
                targets.Add(caller);
            }
        }

        bool needsProofTrust = targets.Any(name => viewed.FindFunction(name) is { } fn
            && (CoreWalk.Statements(fn.Body).OfType<CoreProof>().Any() || KeeperVerdicts.ChecksOf(fn).Any()))
            || viewed.Functions.Any(f => CoreWalk.MeasureHelpers(f).Any(h => viewed.FindFunction(h) is { } helper && facts.UsesFunctions(helper)));
        var reached = new HashSet<string>(targets, StringComparer.Ordinal);
        var pending = new Stack<string>(targets);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (viewed.FindFunction(pending.Pop()) is not { } current)
            {
                continue;
            }

            IEnumerable<string> callees = CoreWalk.Expressions(current.Body).OfType<CoreCall>().Select(static c => c.Function)
                .Concat(CoreWalk.Statements(current.Body).OfType<CoreProof>().SelectMany(static p => p.Lemma is { } lemma ? [lemma] : Array.Empty<string>()))
                .Concat(CoreWalk.Statements(current.Body).OfType<CoreProof>().SelectMany(ProofSteps.Parts).SelectMany(CoreWalk.Within).OfType<CoreCall>().Select(static c => c.Function));
            foreach (string callee in needsProofTrust ? callees.Concat(facts.Needs(current)) : callees)
            {
                if (needsProofTrust && CoreWalk.IsPromiseHelper(callee) && reached.Add(callee))
                {
                    pending.Push(callee);
                    continue;
                }

                if (!reached.Add(callee) || CoreWalk.IsPromiseHelper(callee) || CoreDataNames.IsHelper(callee)
                    || viewed.FindFunction(callee) is not { } found)
                {
                    continue;
                }

                pending.Push(callee);
                if (needsProofTrust
                    || found.IsLemma
                    || facts.CallsItself(found.Name)
                    || CoreWalk.Statements(found.Body).Any(static s => s is CoreLoop { Quantifier: null }))
                {
                    targets.Add(found.Name);
                }
            }
        }

        foreach (CoreFunction lifted in viewed.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CoreWalk.IsPromiseHelper(lifted.Name) && !CoreDataNames.IsHelper(lifted.Name)
                && Verifier.IsNamedOrLifted(lifted.Name, targets))
            {
                targets.Add(lifted.Name);
            }
        }

        return targets;
    }

    private static ObligationSet Build(CoreProgram program, ProofEffort effort, List<VerifiedHint>? verified, IReadOnlySet<string> dropped, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        program = ProofSteps.View(program);
        var facts = new ProgramFacts(program, cancellationToken);
        var obligations = new List<Obligation>();
        var functions = new List<FunctionSummary>();
        var trusts = new List<ProofTrust>();
        var proved = new Dictionary<string, bool>(StringComparer.Ordinal);
        int goals = 0;
        int letGoals = 0;
        long hintWork = 0;
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction function in tasks.WalkOrder(program.Functions))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name) || (only is not null && !only.Contains(function.Name))
                || tasks.SkipsWalk(function.Name, functions))
            {
                continue;
            }

            string? mayNotFinish = Termination.Open(function, facts);
            IReadOnlyList<RangeHint> live = Candidates(function);
            HashSet<CoreStatement> lets = Walker.NameableLets(function);
            Walker? walker = null;
            for (int round = 0; (live.Count > 0 || lets.Count > 0) && walker is null; round++)
            {
                var trial = new Walker(program, facts, function)
                {
                    Mode = new WalkMode { Hints = live, CheckHints = live.Count > 0, NamedLets = lets, Dropped = dropped, SkipTwins = effort.ForBuild },
                };
                if (!trial.Walk() || round >= MostRounds || goals + trial.HintGoals.Count > MostHintGoals)
                {
                    live = [];
                    lets.Clear();
                    break;
                }

                if (letGoals + trial.LetGoals.Count > MostLetGoals)
                {
                    lets.Clear();
                    continue;
                }

                goals += trial.HintGoals.Count;
                letGoals += trial.LetGoals.Count;
                var failed = new HashSet<int>();
                foreach (HintGoal goal in trial.HintGoals)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!failed.Contains(goal.Hint) && !Holds(goal.Obligation))
                    {
                        failed.Add(goal.Hint);
                    }
                }

                var unnamed = new HashSet<CoreStatement>(ReferenceEqualityComparer.Instance);
                foreach (LetGoal goal in trial.LetGoals)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!unnamed.Contains(goal.Let) && !Holds(goal.Obligation))
                    {
                        unnamed.Add(goal.Let);
                    }
                }

                if (failed.Count == 0 && unnamed.Count == 0)
                {
                    walker = trial;
                }
                else
                {
                    live = [.. live.Where(h => !failed.Contains(h.Id))];
                    lets.ExceptWith(unnamed);
                }
            }

            if (walker is null)
            {
                walker = new Walker(program, facts, function) { Mode = new WalkMode { Dropped = dropped, SkipTwins = effort.ForBuild } };
                if (!walker.Walk())
                {
                    functions.Add(new FunctionSummary(function.Name, mayNotFinish, walker.WalkLimit));
                    continue;
                }
            }

            verified?.AddRange(walker.Mode.Hints.Select(h => new VerifiedHint(function.Name, h.Describe(function))));
            obligations.AddRange(walker.Found.Select(o => o with { Inputs = walker.Inputs }));
            trusts.AddRange(walker.Trusts);
            functions.Add(new FunctionSummary(function.Name, mayNotFinish, null));
        }

        bool Holds(Obligation goal)
        {
            string key = goal.Goal.Text + "\n" + string.Join("\n", goal.Assumptions.Select(static a => a.Text));
            if (!proved.TryGetValue(key, out bool holds))
            {
                if (effort.FileWorkBudget <= 0 || hintWork > effort.FileWorkBudget)
                {
                    holds = false;
                }
                else
                {
                    (ObligationResult hintResult, long spent) = Verifier.ProveWithWork(goal, effort with { ForBuild = false }, cancellationToken);
                    hintWork += spent;
                    holds = hintResult.Proved;
                }

                proved.Add(key, holds);
            }

            return holds;
        }

        List<FunctionSummary> tests = only is null
            ? ObligationGenerator.TestCallers(program, facts, obligations, trusts)
            : ObligationGenerator.TestCallers(program, facts, obligations, trusts, dropped, only);
        return new ObligationSet(obligations, functions) { Tests = tests, Trusts = trusts, HintWork = hintWork };
    }
}
