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

    internal static ObligationSet Without(CoreProgram program, ProofEffort effort, IReadOnlySet<string> dropped, IReadOnlySet<string> only, CancellationToken cancellationToken) =>
        Build(program, effort, null, dropped, only, cancellationToken);

    private static ObligationSet Build(CoreProgram program, ProofEffort effort, List<VerifiedHint>? verified, IReadOnlySet<string> dropped, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(program);
        program = ProofSteps.View(program);
        var facts = new ProgramFacts(program);
        var obligations = new List<Obligation>();
        var functions = new List<FunctionSummary>();
        var trusts = new List<ProofTrust>();
        var proved = new Dictionary<string, bool>(StringComparer.Ordinal);
        int goals = 0;
        foreach (CoreFunction function in program.Functions)
        {
            if (CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name) || (only is not null && !only.Contains(function.Name)))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            string? mayNotFinish = Termination.Open(function, facts);
            IReadOnlyList<RangeHint> live = Candidates(function);
            Walker? walker = null;
            for (int round = 0; live.Count > 0 && walker is null; round++)
            {
                var trial = new Walker(program, facts, function) { Mode = new WalkMode { Hints = live, CheckHints = true, Dropped = dropped } };
                if (!trial.Walk() || round >= MostRounds || goals + trial.HintGoals.Count > MostHintGoals)
                {
                    live = [];
                    break;
                }

                goals += trial.HintGoals.Count;
                var failed = new HashSet<int>();
                foreach (HintGoal goal in trial.HintGoals)
                {
                    if (failed.Contains(goal.Hint))
                    {
                        continue;
                    }

                    string key = goal.Obligation.Goal.Text + "\n" + string.Join("\n", goal.Obligation.Assumptions.Select(static a => a.Text));
                    if (!proved.TryGetValue(key, out bool holds))
                    {
                        holds = Verifier.Prove(goal.Obligation, effort with { ForBuild = false }, cancellationToken).Proved;
                        proved.Add(key, holds);
                    }

                    if (!holds)
                    {
                        failed.Add(goal.Hint);
                    }
                }

                if (failed.Count == 0)
                {
                    walker = trial;
                }
                else
                {
                    live = [.. live.Where(h => !failed.Contains(h.Id))];
                }
            }

            if (walker is null)
            {
                walker = new Walker(program, facts, function) { Mode = new WalkMode { Dropped = dropped } };
                if (!walker.Walk())
                {
                    walker = null;
                }
            }

            if (walker is null)
            {
                functions.Add(new FunctionSummary(function.Name, mayNotFinish, Limits.TooManyPaths));
                continue;
            }

            verified?.AddRange(walker.Mode.Hints.Select(h => new VerifiedHint(function.Name, h.Describe(function))));
            obligations.AddRange(walker.Found.Select(o => o with { Inputs = walker.Inputs }));
            trusts.AddRange(walker.Trusts);
            functions.Add(new FunctionSummary(function.Name, mayNotFinish, null));
        }

        List<FunctionSummary> tests = only is null
            ? ObligationGenerator.TestCallers(program, facts, obligations, trusts)
            : ObligationGenerator.TestCallers(program, facts, obligations, trusts, dropped, only);
        return new ObligationSet(obligations, functions) { Tests = tests, Trusts = trusts };
    }
}
