using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

public static class TwinPromises
{
    public static CoreFunction? SimpleOf(CoreProgram program, CoreFunction function)
    {
        if (!function.IsPublic || function.IsLemma || function.Name.Contains('$', StringComparison.Ordinal)
            || program.Modules is not { } modules || !modules.FunctionModules.TryGetValue(function.Name, out string? owner)
            || !modules.Refinements.TryGetValue(owner, out string? simple)
            || program.Routes.Any(route => !route.IsWrittenPublic && string.Equals(route.Function, function.Name, StringComparison.Ordinal)))
        {
            return null;
        }

        string name = program.NameInFile(function);
        return name.Contains('.', StringComparison.Ordinal) ? null : program.FindFunction(simple + "." + name);
    }

    public static bool MayHoldDecimals(CoreProgram program, CoreType type) => ProgramFacts.MayHoldFloat(program, type);

    internal static IEnumerable<(CoreFunction Lemma, CorePromise Ensures)> LemmasOf(CoreProgram program, CoreFunction fast, CoreFunction simple)
    {
        if (fast.ReturnType == CoreType.Nothing || ProgramFacts.MayHoldFloat(program, fast.ReturnType) || fast.Parameters.Any(static p => p.IsChangeable)
            || !Agni.Semantics.ProofCode.IsProofFile(program.Source.Path))
        {
            yield break;
        }

        foreach (CoreFunction lemma in program.Functions.Where(f => f.IsLemma && program.SourceAt(f.Span) == program.Source
            && f.Parameters.Select(static p => p.Type).SequenceEqual(fast.Parameters.Select(static p => p.Type))
            && f.Parameters.Select(static p => p.RangeShape).SequenceEqual(fast.Parameters.Select(static p => p.RangeShape))
            && f.Parameters.Select(static p => p.RangeType).SequenceEqual(fast.Parameters.Select(static p => p.RangeType))))
        {
            foreach (CorePromise promise in lemma.Promises.Where(static p => p.Kind == CorePromiseKind.Ensures))
            {
                if (program.FindFunction(promise.Helper) is not { } helper
                    || helper.Body.Count == 0 || helper.Body[^1] is not CoreJump { Kind: CoreJumpKind.Return, Value: CorePrimitive
                        { Operation: CoreOperation.Equal, Arguments: [var left, var right] } }
                    || helper.Body.SkipLast(1).Any(static s => s is not (CoreSet or CoreCheck { Kind: CoreCheckKind.Requires })))
                {
                    continue;
                }

                var assigned = new Dictionary<int, CoreExpression>();
                CoreExpression Resolve(CoreExpression expression) =>
                    expression is CoreRead read && assigned.TryGetValue(read.Local.Index, out CoreExpression? value) ? value : expression;
                foreach (CoreSet set in helper.Body.OfType<CoreSet>())
                {
                    assigned[set.Local.Index] = Resolve(set.Value);
                }

                if (Resolve(left) is not CoreCall first || Resolve(right) is not CoreCall second)
                {
                    continue;
                }

                bool ReadsParameters(CoreCall call) => call.Arguments.Count == lemma.Parameters.Count
                    && call.Arguments.Select((a, i) => Resolve(a) is CoreRead read && read.Local.Index == helper.Parameters[i].Index).All(static same => same);
                if (((first.Function == fast.Name && second.Function == simple.Name) || (first.Function == simple.Name && second.Function == fast.Name))
                    && ReadsParameters(first) && ReadsParameters(second))
                {
                    yield return (lemma, promise);
                }
            }
        }
    }

    internal static CorePromise Describe(CoreFunction function, CoreFunction simple) =>
        new(CorePromiseKind.Ensures, function.Name + "$twin", "same answers as " + simple.Name, function.NameSpan);
}

internal sealed partial class Walker
{
    private CoreFunction? twin;
    private List<Sym> twinInputs = [];
    private List<Formula> twinRequires = [];
    private List<ReturnedPath>? twinReturns;
    private bool readingTwin;

    private bool ChecksTwinSafety => !Mode.SkipTwins && facts.ChecksTwinSafety(function.Name);

    private void CheckTwinSafety(Formula goal, PathState path, Agni.Diagnostics.TextSpan span) =>
        Found.Add(new Obligation(function.Name, ObligationKind.TwinSafety, null, null, span, goal, path.Facts, path.Limits.FirstOrDefault()));

    private void StartTwin(List<Sym> arguments, PathState path)
    {
        twin = Mode.SkipTwins ? null : TwinPromises.SimpleOf(program, function);
        if (twin is null)
        {
            return;
        }

        twinInputs = arguments;
        twinRequires = [];
        foreach (CorePromise requirement in twin.Promises.Where(static p => p.Kind == CorePromiseKind.Requires))
        {
            Formula required = Inline(requirement.Helper, arguments, path);
            twinRequires.Add(required);
            path.Assume(required);
        }

        if (Mode.Bound == 0)
        {
            foreach (var (lemma, ensures) in TwinPromises.LemmasOf(program, function, twin))
            {
                PathState entry = path.Copy();
                Formula domain = Formula.AllOf(lemma.Promises.Where(static p => p.Kind == CorePromiseKind.Requires)
                    .Select(p => Inline(p.Helper, arguments, entry)));
                Found.Add(new Obligation(function.Name, ObligationKind.TwinLemma, ensures.Helper, null,
                    function.NameSpan, domain, entry.Facts, entry.Limits.FirstOrDefault()));
            }
        }
    }

    private IReadOnlyList<Sym> Mutations(PathState path) =>
        [.. function.Parameters.Where(static p => p.Kind == CoreLocalKind.MutParameter).Select(p => Read(p, null, path))];

    private void CompareTwin(Sym? value, PathState path)
    {
        if (twin is not { } simple)
        {
            return;
        }

        CorePromise promise = TwinPromises.Describe(function, simple);
        string? why = null;
        if (!facts.IsSteady(function.Name) || !facts.IsSteady(simple.Name) || function.TypeParameters.Count > 0)
        {
            why = "the prover cannot compare both implementations of this function yet";
        }
        else if (simple.Parameters.All(static p => p.Kind != CoreLocalKind.MutParameter)
            && path.Memo.TryGetValue(CallKey(simple.Name, twinInputs), out Sym? remembered))
        {
            AddTwin(promise, Same(value ?? NothingSym.Value, remembered, path, twins: true), path, null);
            return;
        }
        else if (Mode.Bound == 0 && CoreWalk.Statements(simple.Body).Any(static s => s is CoreLoop || s is CoreSequenceLoop))
        {
            why = ProgramFacts.MayHoldFloat(program, function.ReturnType)
                ? "the simple function has a loop; --bounded may help"
                : "the simple function has a loop; a lemma about its result or --bounded may help";
        }
        else
        {
            twinReturns ??= TwinReturns(simple);
            if (twinReturns.Count > 0)
            {
                IReadOnlyList<Sym> mutations = Mutations(path);
                foreach (ReturnedPath other in twinReturns)
                {
                    PathState pair = path.Copy();
                    pair.Facts = pair.Facts.AddRange(other.Facts);
                    var equal = new List<Formula> { Same(value ?? NothingSym.Value, other.Value ?? NothingSym.Value, pair, twins: true) };
                    equal.AddRange(mutations.Zip(other.Mutations, (a, b) => Same(a, b, pair, twins: true)));
                    AddTwin(promise, Formula.AllOf(equal), pair, other.Limits.FirstOrDefault());
                }

                return;
            }

            why = "no return of the simple function could be followed";
        }

        AddTwin(promise, Formula.False, path, why);
    }

    private List<ReturnedPath> TwinReturns(CoreFunction simple)
    {
        var other = new Walker(program, facts, simple)
        {
            Mode = Mode with { Nested = true, Hints = [], CheckHints = false, NamedLets = new HashSet<CoreStatement>(ReferenceEqualityComparer.Instance) },
            names = names,
            opaque = opaque,
            readingTwin = true,
            returns = [],
        };
        PathState entry = PathState.Empty();
        for (int i = 0; i < twinInputs.Count; i++)
        {
            entry.Locals = entry.Locals.SetItem(simple.Parameters[i].Index, twinInputs[i]);
        }

        if (simple.Decreases is { } decreases)
        {
            other.entryMeasure = other.Measured(probe => other.InlineTerm(decreases.Helper, twinInputs, probe), entry);
        }

        if (Mode.Bound > 0 && Mode.TwinListLength is null)
        {
            foreach (Formula required in twinRequires)
            {
                entry.Assume(required);
            }
        }

        other.Run(entry, new Continuation(new SequenceFrame(simple.Body, 0), new Continuation(new BodyDoneFrame(), null)));
        opaque = other.opaque;
        Cutoffs.AddRange(other.Cutoffs.Select(cutoff => cutoff with { Function = function.Name }));
        if (Mode.TwinListLength is not null)
        {
            CorePromise promise = TwinPromises.Describe(function, simple);
            foreach (Obligation safety in other.Found)
            {
                Found.Add(safety with { Function = function.Name, Kind = ObligationKind.Twin, Helper = promise.Helper, Operation = null, Check = null });
            }
        }

        return other.returns;
    }

    private static string CallKey(string name, IReadOnlyList<Sym> values) =>
        name + "(" + string.Join(",", values.Select(static v => v.Key)) + ")";

    private void AddTwin(CorePromise promise, Formula goal, PathState path, string? limit)
    {
        if (Found.Count >= ObligationGenerator.MaxObligations)
        {
            throw new TooManyPaths();
        }

        Found.Add(new Obligation(function.Name, ObligationKind.Twin, promise.Helper, null, function.NameSpan,
            goal, path.Facts, limit ?? path.Limits.FirstOrDefault()) { TwinComparison = true });
    }
}
