using System.Numerics;
using Agni.Core;
using Agni.Prover;
using Agni.Runtime;

namespace Agni.Obligations;

public static class ObligationGenerator
{
    public const int MaxPaths = 2000;

    public const int MaxObligations = 3000;

    public static ObligationSet Generate(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        program = ProofSteps.View(program);
        var facts = new ProgramFacts(program);
        var obligations = new List<Obligation>();
        var functions = new List<FunctionSummary>();
        var trusts = new List<ProofTrust>();
        ParallelTasks tasks = ParallelTasks.Of(program);
        foreach (CoreFunction function in tasks.WalkOrder(program.Functions))
        {
            if (CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name) || tasks.SkipsWalk(function.Name, functions))
            {
                continue;
            }

            if (function.Library is not null)
            {
                functions.Add(new FunctionSummary(function.Name, null, null));
                continue;
            }

            string? mayNotFinish = Termination.Open(function, facts);
            var walker = new Walker(program, facts, function);
            if (walker.Walk())
            {
                obligations.AddRange(walker.Found.Select(o => o with { Inputs = walker.Inputs }));
                trusts.AddRange(walker.Trusts);
                functions.Add(new FunctionSummary(function.Name, mayNotFinish, null));
            }
            else
            {
                functions.Add(new FunctionSummary(function.Name, mayNotFinish, walker.WalkLimit));
            }
        }

        List<FunctionSummary> tests = TestCallers(program, facts, obligations, trusts);
        return new ObligationSet(obligations, functions) { Tests = tests, Trusts = trusts };
    }

    internal static List<FunctionSummary> TestCallers(CoreProgram program, ProgramFacts facts, List<Obligation> obligations, List<ProofTrust> trusts) =>
        TestCallers(program, facts, obligations, trusts, null, null);

    internal static List<FunctionSummary> TestCallers(
        CoreProgram program, ProgramFacts facts, List<Obligation> obligations, List<ProofTrust> trusts, IReadOnlySet<string>? dropped, IReadOnlySet<string>? only)
    {
        var tests = new List<FunctionSummary>();
        foreach (CoreFunction test in program.Tests)
        {
            facts.CancellationToken.ThrowIfCancellationRequested();
            string caller = LoopVerdicts.TestCaller(test.Name);
            if (only is not null && !only.Contains(caller))
            {
                continue;
            }

            var walker = new Walker(program, facts, test) { Mode = dropped is null ? WalkMode.Plain : new WalkMode { Dropped = dropped } };

            if (walker.Walk())
            {
                obligations.AddRange(walker.Found.Where(static o => o.Kind is ObligationKind.Requires or ObligationKind.ProofStep
                    or ObligationKind.InvariantStart or ObligationKind.InvariantKept or ObligationKind.DecreasesBounded or ObligationKind.DecreasesShrinks
                    || o.Check is { IsRangeFit: true } && o.Kind == ObligationKind.InnerCheck)
                    .Select(o => o with { Function = caller, Test = test.Name }));
                trusts.AddRange(walker.Trusts.Select(t => t with { Function = caller }));
                tests.Add(new FunctionSummary(test.Name, null, null));
            }
            else
            {
                tests.Add(new FunctionSummary(test.Name, null, walker.WalkLimit));
            }
        }

        return tests;
    }
}

internal sealed class TooManyPaths : Exception
{
    public TooManyPaths()
    {
    }

    public TooManyPaths(string message)
        : base(message)
    {
    }

    public TooManyPaths(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal sealed class UnsupportedCoreForm : Exception;

internal abstract record Frame;

internal sealed record SequenceFrame(IReadOnlyList<CoreStatement> Statements, int Index) : Frame;

internal sealed record LoopTestFrame(CoreLoop Loop, MeasureValue? Measure) : Frame;

internal sealed record BodyEndFrame(CoreLoop Loop, MeasureValue? Measure) : Frame;

internal sealed record BackEdgeFrame(CoreLoop Loop, MeasureValue? Measure) : Frame;

internal sealed record LoopExitFrame(CoreLoop Loop) : Frame;

internal sealed record EndFrame : Frame;

internal sealed record Continuation(Frame Head, Continuation? Tail);

internal sealed partial class Walker
{
    private readonly CoreProgram program;

    private readonly ProgramFacts facts;

    private readonly CoreFunction function;

    private NameMaker names = new();

    private readonly Dictionary<CoreLoop, HashSet<int>> changedByLoop = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<string, int> opaqueConstants = new(StringComparer.Ordinal);

    private int paths;

    private MeasureValue? entryMeasure;
    private PromiseSite? checking;

    private int opaque;

    private int lineGroups;

    private int lineGroup;

    private List<Formula>? lineFacts;

    private bool lineAssumed;

    public Walker(CoreProgram program, ProgramFacts facts, CoreFunction function)
    {
        this.program = program;
        this.facts = facts;
        this.function = function;
    }

    public List<Obligation> Found { get; } = [];

    public IReadOnlyList<ParameterInput> Inputs { get; private set; } = [];

    private IReadOnlyList<ParameterInput> screenInputs = [];

    private string? entryFitHelper;

    public string? WalkLimit { get; private set; }

    public bool Walk()
    {
        try
        {
            PathState path = PathState.Empty();
            var arguments = new List<Sym>();
            realInputs = function.IsLemma && facts.UsesFunctions(function);
            foreach (CoreLocal parameter in function.Parameters)
            {
                facts.CancellationToken.ThrowIfCancellationRequested();
                Sym value = WithItemRule(FreshReal(parameter.Type, parameter.RangeType, parameter.Name, path), parameter.RangeShape);
                if (Mode.TwinListLength is { } count && value is ListSym list)
                {
                    Term length = Term.Number(count);
                    path.Assume(Formula.Equal(list.Length, length));
                    value = new ListSym(list.List, list.Start, length, list.Element) { Written = count, ElementRange = list.ElementRange, ItemsFit = list.ItemsFit };
                }
                path.Locals = path.Locals.SetItem(parameter.Index, value);
                arguments.Add(value);
            }

            realInputs = false;
            PrepareKeeperInputs(arguments, path);
            Inputs = [.. function.Parameters.Select((p, i) => new ParameterInput(p, InputShapes.Of(arguments[i], p.Type)))];

            foreach (CorePromise promise in function.Promises.Where(static p => p.Kind == CorePromiseKind.Requires))
            {
                entryFitHelper = promise.Helper;
                try
                {
                    path.Assume(Inline(promise.Helper, arguments, path));
                }
                finally
                {
                    entryFitHelper = null;
                }
            }

            AssumeInheritedRequirements(arguments, path);
            StartTwin(arguments, path);

            if (function.Decreases is { } shrinking)
            {
                entryMeasure = Measured(probe => InlineTerm(shrinking.Helper, arguments, probe), path);
            }

            if (function.IsLemma)
            {
                screenInputs = Inputs;
                Inputs = [];
            }

            Run(path, new Continuation(new SequenceFrame(function.Body, 0), new Continuation(new BodyDoneFrame(), null)));
            SettleMarkers();
            PruneLetChains();
            Found.AddRange(givenUp.Values);
            return true;
        }
        catch (Exception stopped) when (stopped is TooManyPaths or UnsupportedCoreForm)
        {
            WalkLimit = stopped is UnsupportedCoreForm ? Limits.Unknown : Limits.TooManyPaths;
            Found.Clear();
            return false;
        }
    }

    private readonly Dictionary<object, Obligation> givenUp = new(ReferenceEqualityComparer.Instance);

    private int lastCount;

    private int exitCount;

    internal int Counted => Found.Count(static o => !o.ComesLast);

    private bool HasTooMany() => Found.Count > ObligationGenerator.MaxObligations && Counted > ObligationGenerator.MaxObligations;

    private void AddLast(Obligation obligation, object site)
    {
        int count = obligation.Check is { IsExitCode: true } ? ++exitCount : ++lastCount;
        if (count <= ObligationGenerator.MaxObligations)
        {
            Found.Add(obligation);
        }
        else
        {
            givenUp.TryAdd(site, obligation with { Goal = Formula.False, Assumptions = [], Limitation = Limits.TooManyPaths, Gap = null });
        }
    }

    private void Run(PathState path, Continuation? next)
    {
        paths++;
        if (paths > ObligationGenerator.MaxPaths || HasTooMany())
        {
            throw new TooManyPaths();
        }

        while (next is not null)
        {
            facts.CancellationToken.ThrowIfCancellationRequested();
            switch (next.Head)
            {
                case SequenceFrame sequence when sequence.Index >= sequence.Statements.Count:
                    next = next.Tail;
                    break;
                case SequenceFrame sequence:
                {
                    CoreStatement statement = sequence.Statements[sequence.Index];
                    next = new Continuation(sequence with { Index = sequence.Index + 1 }, next.Tail);
                    next = Execute(statement, path, next);
                    break;
                }

                case LoopTestFrame test:
                {
                    Formula condition = Truth(test.Loop.Condition, null, path, promise: false);
                    LoopTest(condition);
                    PathState inside = path.Copy();
                    inside.Assume(condition);
                    var body = new Continuation(
                        new SequenceFrame(test.Loop.Body, 0),
                        new Continuation(new BodyEndFrame(test.Loop, test.Measure), new Continuation(new LoopExitFrame(test.Loop), next.Tail)));
                    Run(inside, body);
                    int exitFrom = path.Facts.Count;
                    path.Assume(Formula.Negate(condition));
                    FinishParallelLoop(test.Loop, path);
                    LoopFacts(path, exitFrom);
                    next = next.Tail;
                    break;
                }

                case BodyEndFrame end:
                    next = new Continuation(
                        new SequenceFrame(end.Loop.Next, 0),
                        new Continuation(new BackEdgeFrame(end.Loop, end.Measure), new Continuation(new EndFrame(), null)));
                    break;
                case BackEdgeFrame back:
                    BackEdge(back, path);
                    next = next.Tail;
                    break;
                case LoopExitFrame:
                    next = next.Tail;
                    break;
                case WalkFrame extra:
                    next = Step(extra, path, next);
                    break;
                case ProofEndFrame done:
                    next = EndProof(done, path, next.Tail);
                    break;
                default:
                    return;
            }
        }
    }

    private Continuation? Execute(CoreStatement statement, PathState path, Continuation next)
    {
        switch (statement)
        {
            case CoreSet set:
            {
                Sym value = NameLet(set, Eval(set.Value, null, path, promise: false), path);
                path.Locals = path.Locals.SetItem(set.Local.Index, value);
                return next;
            }
            case CoreDo effect:
                Eval(effect.Value, null, path, promise: false);
                return next;
            case CoreIf choice:
            {
                Formula condition = Truth(choice.Condition, null, path, promise: false);
                if ((readingTwin || twin is not null) && Logic.Value(condition) is { } known)
                {
                    return new Continuation(new SequenceFrame(known ? choice.Then : choice.Else, 0), next);
                }
                PathState other = path.Copy();
                other.Assume(Formula.Negate(condition));
                Run(other, new Continuation(new SequenceFrame(choice.Else, 0), next));
                path.Assume(condition);
                return new Continuation(new SequenceFrame(choice.Then, 0), next);
            }

            case CoreYield item:
                Eval(item.Value, null, path, promise: false);
                return next;
            case CoreSequenceLoop loop:
                return EnterSequenceLoop(loop, path, next);
            case CoreLoop { Quantifier: null } loop when Mode.Bound > 0:
                return Unroll(loop, next);
            case CoreLoop loop:
                return EnterLoop(loop, path, next);
            case CoreJump { Kind: CoreJumpKind.Return } jump:
                Returned(jump.Value is null ? null : Eval(jump.Value, null, path, promise: false), path);
                return null;
            case CoreJump { Kind: CoreJumpKind.Break } jump:
                return Unwind(next, frame => frame is LoopExitFrame exit && exit.Loop.Id == jump.Loop)?.Tail;
            case CoreJump jump:
                return Unwind(next, frame => (frame is BodyEndFrame end && end.Loop.Id == jump.Loop) || (frame is RoundEndFrame round && round.Loop.Id == jump.Loop));
            case CoreCheck { Kind: CoreCheckKind.Invariant }:
                return next;
            case CoreCheck { Kind: CoreCheckKind.KeeperMade or CoreCheckKind.KeeperVisitEnd } kept:
                KeeperCheck(kept, path);
                return next;
            case CoreCheck check:
                Check(check, path);
                return next;
            case CoreProof when readingTwin:
                return next;
            case CoreProof proof:
                return StartProof(proof, path, next);
            default:
                path.Note(Limits.Unknown);
                return next;
        }
    }

    private static Continuation? Unwind(Continuation? next, Func<Frame, bool> target)
    {
        while (next is not null && !target(next.Head))
        {
            next = next.Tail;
        }

        return next;
    }

    private void Havoc(CoreLoop loop, PathState path)
    {
        if (!changedByLoop.TryGetValue(loop, out HashSet<int>? changed))
        {
            changed = CoreWalk.Changed(loop);
            changedByLoop.Add(loop, changed);
        }

        bool rows = DatabaseUse.ReadsRows(loop);
        bool unexplained = !rows && changed.Count > 0 && !loop.Promises.Any(static p => p.IsInvariant);
        bool outer = names.InLoop;
        names.InLoop = outer || unexplained;
        try
        {
            foreach (int index in changed.Order())
            {
                CoreLocal local = function.Locals[index];
                path.Locals = path.Locals.SetItem(index, Fresh(local.Type, local.Name, path, 0));
            }
        }
        finally
        {
            names.InLoop = outer;
        }

        KeepersInLoop(loop, path);
        if (rows)
        {
            path.Note(Limits.Database);
        }

        if (unexplained)
        {
            path.Note(Limits.Loop);
        }
    }

    private void Check(CoreCheck check, PathState path)
    {
        if (check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures)
        {
            (int outerGroup, List<Formula>? outerFacts) = (lineGroup, lineFacts);
            try
            {
                CheckLine(check, path);
            }
            finally
            {
                (lineGroup, lineFacts) = (outerGroup, outerFacts);
            }
        }
        else
        {
            CheckOther(check, path);
        }
    }

    private void CheckLine(CoreCheck check, PathState path)
    {
        ObligationKind kind = check.Kind == CoreCheckKind.Requires ? ObligationKind.Requires : ObligationKind.Ensures;
        string key = (check.Condition as CoreCall)?.Function ?? check.Description;
        var site = kind == ObligationKind.Ensures ? check.Condition.Span : check.Span;
        PromiseLine? last = path.Lines.Count > 0 ? path.Lines[^1] : null;
        if (last is null || last.Kind != kind || last.Span != site || path.Lines.Any(l => string.Equals(l.Helper, key, StringComparison.Ordinal)))
        {
            path.Lines = [];
            lineGroup = ++lineGroups;
        }
        else
        {
            lineGroup = last.Group;
        }

        lineFacts = [];
        lineAssumed = false;
        CheckOther(check, path);
        if (lineAssumed)
        {
            path.Lines = path.Lines.Add(new PromiseLine(kind, site, key, check.Description, lineGroup, [.. lineFacts]));
        }
    }

    private Obligation Leaning(Obligation obligation, PathState path)
    {
        var earlier = path.Lines.Where(l => l.Group == lineGroup && l.Kind == obligation.Kind).ToList();
        if (earlier.Count == 0)
        {
            return obligation with { Group = lineGroup };
        }

        var assumed = new HashSet<Formula>(earlier.SelectMany(static l => l.Assumed), ReferenceEqualityComparer.Instance);
        return obligation with
        {
            Group = lineGroup,
            Leans = [.. earlier.Select(static l => new PromiseLean(l.Helper, l.Text))],
            Alone = [.. obligation.Assumptions.Where(a => !assumed.Contains(a))],
        };
    }

    private void CheckOther(CoreCheck check, PathState path)
    {
        int known = path.Limits.Count;
        int nested = path.NestedNotes;
        checking = check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures
            ? new PromiseSite(check.Kind == CoreCheckKind.Requires ? ObligationKind.Requires : ObligationKind.Ensures, (check.Condition as CoreCall)?.Function, check.Span, check)
            : null;
        ensuresWrittenItemVisits = 0;
        Formula condition;
        try
        {
            condition = Truth(check.Condition, null, path, promise: false);
        }
        finally
        {
            checking = null;
        }

        if (check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures)
        {
            string? helper = (check.Condition as CoreCall)?.Function;
            string? gap = path.Limits.Count == known ? Unbounded(condition, path) : null;
            string? limit = path.NestedNotes > nested
                ? Limits.NestedPromise
                : gap is not null ? null
                : path.Limits.Count <= known && path.Limits.FirstOrDefault() is Limits.DecimalsAndText
                    ? LimitOf(Logic.TermsOf(condition), path, division: false)
                    : Limits.Sharpen(PathLimit(path, known, Logic.NamesOf(condition)), condition);
            Found.Add(Leaning(
                new Obligation(
                    function.Name,
                    check.Kind == CoreCheckKind.Requires ? ObligationKind.Requires : ObligationKind.Ensures,
                    helper,
                    null,
                    check.Span,
                    condition,
                    path.Facts,
                    limit)
                {
                    Check = check,
                    ScreenInputs = check.Kind == CoreCheckKind.Ensures ? screenInputs : [],
                    Gap = limit is null ? gap ?? Unbounded(condition, path) : null,
                },
                path));
        }

        if (Proving(path) && check.Kind != CoreCheckKind.Ensures)
        {
            if (check.IsRangeFit)
            {
                Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, check.Span, condition, path.Facts, Limits.RangeInProof + program.ShownName(check.Promiser)));
            }

            return;
        }

        if (ChecksTwinSafety && check.Kind is CoreCheckKind.Present or CoreCheckKind.RangeRule or CoreCheckKind.Failed)
        {
            var goal = check.Kind == CoreCheckKind.Failed ? Formula.False : condition;
            CheckTwinSafety(goal, path, check.Span);
        }

        if (check.IsRangeFit || ((check.Kind is CoreCheckKind.Assert || check.IsUnwrap) && function.Kind == CoreFunctionKind.Function && !function.IsLemma)
            || (check.Kind is CoreCheckKind.Assert or CoreCheckKind.Present or CoreCheckKind.RangeRule or CoreCheckKind.Failed
                && ProofCalls.Of(program).Contains(function.Name)))
        {
            Formula goal = check.Kind == CoreCheckKind.Failed ? Formula.False : condition;
            AddInnerCheck(check, goal, path, known);
        }

        int count = path.Facts.Count;
        path.Assume(condition);
        if (lineFacts is not null && check.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures)
        {
            lineAssumed = true;
            if (path.Facts.Count > count)
            {
                lineFacts.Add(path.Facts[^1]);
            }
        }
    }

    private void AddInnerCheck(CoreCheck check, Formula goal, PathState path, int known)
    {
        string? limit = Limits.Sharpen(PathLimit(path, known, Logic.NamesOf(goal)), goal);
        var obligation = new Obligation(function.Name, ObligationKind.InnerCheck, null, null, check.Span, goal, path.Facts.AddRange(binders), limit)
        {
            Check = check,
            Gap = limit is null ? Unbounded(goal, path) : null,
        };
        if (check.IsUnwrap)
        {
            AddLast(obligation, check);
        }
        else
        {
            Found.Add(obligation);
        }
    }

    private void ExitCode(CoreCheck check, Term number, PathState path)
    {
        Formula fits = Ranges.Within(number, CheckedProgram.SmallestExitCode, CheckedProgram.LargestExitCode);
        string? limit = LimitOf([number], path, division: false);
        AddLast(new Obligation(function.Name, ObligationKind.InnerCheck, null, null, check.Span, fits, path.Facts, limit)
        {
            Check = check,
            Gap = limit is null ? Unbounded(fits, path) : null,
        }, check);
    }

    private void DotNetNumber(CoreForeignCall call, Term number, (long Min, long Max) limits, PathState path)
    {
        if (Proving(path))
        {
            return;
        }

        Formula fits = Ranges.Within(number, limits.Min, limits.Max);
        AddLast(new Obligation(function.Name, ObligationKind.DotNetNumber, null, null, call.Span, fits, path.Facts, LimitOf([number], path, division: false))
        {
            DotNetCall = call,
        }, call);
        path.Assume(fits);
    }

    private void PromiseArithmetic(CorePrimitive primitive, List<Sym> values, Term? value, PathState path)
    {
        if (checking is not { } site || Proving(path))
        {
            return;
        }

        var goals = new List<Formula>();
        if (primitive.Operation is CoreOperation.DivideInt or CoreOperation.RemainderInt)
        {
            goals.Add(Formula.Negate(Formula.Equal(AsTerm(values[1], path), Term.Number(BigInteger.Zero))));
        }

        if (value is not null)
        {
            goals.Add(Ranges.Int(value));
        }

        Formula goal = Formula.AllOf(goals);
        string? limit = site.Check is null ? Limits.InvariantArithmetic : Limits.PromiseArithmetic;
        if (value is not null && goals.Count == 1 && Interval(value, path, []) is var (low, high) && low >= Ranges.Smallest && high <= Ranges.Largest)
        {
            limit = null;
        }

        bool quantifiedAddition = binders.Count > 0 && primitive.Operation == CoreOperation.AddInt;
        var obligation = new Obligation(
            function.Name,
            site.Kind,
            site.Helper,
            null,
            site.Span,
            goal,
            quantifiedAddition ? path.Facts.AddRange(binders) : path.Facts,
            limit)
        {
            Check = site.Check,
        };
        Found.Add(site.Check is not null && lineFacts is not null ? Leaning(obligation, path) : obligation);
        if (quantifiedAddition)
        {
            return;
        }

        int before = path.Facts.Count;
        path.Assume(goal);
        if (site.Check is not null && lineFacts is not null && path.Facts.Count > before)
        {
            lineFacts.Add(path.Facts[^1]);
        }
    }

    private void Overflow(CorePrimitive primitive, Term value, PathState path)
    {
        if (Proving(path))
        {
            return;
        }

        string? limit = LimitOf([value], path, division: true);
        Formula range = Ranges.Int(value);
        Found.Add(new Obligation(function.Name, ObligationKind.Overflow, null, primitive, primitive.Span, range, OverflowFacts(value, path), limit)
        {
            Beyond = Beyond.Overflows(value, path.Facts),
        });
        ChainFact(range, value);
        path.Assume(range);
    }

    private static Sym WithItemRule(Sym value, CoreRangeShape? shape)
    {
        if (shape?.Argument(0)?.Range is not { } rule)
        {
            return value;
        }

        return value switch
        {
            ListSym list => new ListSym(list.List, list.Start, list.Length, list.Element) { Written = list.Written, ElementRange = rule, ItemsFit = list.ItemsFit },
            SetSym set => new SetSym(new ListSym(set.Items.List, set.Items.Start, set.Items.Length, set.Items.Element) { Written = set.Items.Written, ElementRange = rule, ItemsFit = set.Items.ItemsFit }),
            _ => value,
        };
    }

    private Sym Fresh(CoreType type, string hint, PathState path, int depth)
    {
        switch (type.Kind)
        {
            case CoreTypeKind.IntType:
            {
                Term term = Term.Name(names.Fresh(hint));
                if (LimitedToInt(path))
                {
                    path.Assume(Ranges.Int(term));
                }

                return new IntSym(term);
            }

            case CoreTypeKind.Byte:
            {
                Term term = Term.Name(names.Fresh(hint));
                path.Assume(Ranges.Within(term, BigInteger.Zero, 255));
                return new IntSym(term);
            }

            case CoreTypeKind.Bool:
                return new BoolSym(Formula.Name(names.Fresh("p_" + hint)));
            case CoreTypeKind.FloatType:
                return FreshFloat(hint, path);
            case CoreTypeKind.Nothing:
                return NothingSym.Value;
            case CoreTypeKind.Text:
                return FreshText(hint, path);
            case CoreTypeKind.List:
                return FreshList(type.Arguments[0], hint, path);
            case CoreTypeKind.Set:
                return new SetSym(FreshList(type.Arguments[0], hint, path));
            case CoreTypeKind.Record when program.FindDataType(type.Name) is { IsKeeper: true } keeper:
                return NewKeeper(keeper, type);
            case CoreTypeKind.Record or CoreTypeKind.Choice when depth < 4 && program.FindDataType(type.Name) is { } data:
            {
                Term tag;
                if (data.IsChoice)
                {
                    tag = Term.Name(names.Fresh(hint + "_case"));
                    path.Assume(Ranges.Within(tag, BigInteger.Zero, data.Cases.Count - 1));
                }
                else
                {
                    tag = Term.Number(BigInteger.Zero);
                }

                var fields = new List<IReadOnlyList<Sym>>();
                Formula? outerWhen = rangeWhen;
                try
                {
                    foreach (CoreCase dataCase in data.Cases)
                    {
                        Formula? when = FieldsWhen(outerWhen, data, tag, dataCase);
                        rangeWhen = when;
                        var made = new List<Sym>();
                        foreach (CoreField field in dataCase.Fields)
                        {
                            Sym value = WithItemRule(Fresh(field.Type, hint + "_" + field.Name, path, depth + 1), field.RangeShape);
                            if (when is not null)
                            {
                                AssumeRange(field.RangeType, value, when, path);
                            }

                            made.Add(value);
                        }

                        fields.Add(made);
                    }
                }
                finally
                {
                    rangeWhen = outerWhen;
                }

                return new DataSym(data, tag, fields);
            }

            default:
                return new OpaqueSym(++opaque, type);
        }
    }

    private OpaqueSym Constant(CoreType type, object value)
    {
        string key = type.Name + ":" + value;
        if (!opaqueConstants.TryGetValue(key, out int id))
        {
            id = ++opaque;
            opaqueConstants.Add(key, id);
        }

        return new OpaqueSym(id, type) { TextLiteral = value as string };
    }
}
