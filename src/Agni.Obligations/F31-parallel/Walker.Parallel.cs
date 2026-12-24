using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed class ParallelTasks
{
    private static readonly ConditionalWeakTable<CoreProgram, ParallelTasks> Known = new();

    private readonly Dictionary<string, string> inlinedOwners = new(StringComparer.Ordinal);

    private readonly HashSet<string> valueOnly = new(StringComparer.Ordinal);

    private ParallelTasks(CoreProgram program, CancellationToken cancellationToken)
    {
        var starts = new Dictionary<string, List<(string Owner, bool InTest)>>(StringComparer.Ordinal);
        var operands = new HashSet<CoreFunctionValue>(ReferenceEqualityComparer.Instance);
        foreach ((CoreFunction owner, bool inTest) in program.Functions.Select(static f => (f, false)).Concat(program.Tests.Select(static t => (t, true))))
        {
            foreach (CoreExpression expression in CoreWalk.Expressions(owner.Body))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expression is CorePrimitive { Operation: CoreOperation.TaskStart, Arguments: [CoreFunctionValue task] })
                {
                    operands.Add(task);
                    if (!starts.TryGetValue(task.Function, out List<(string, bool)>? sites))
                    {
                        sites = [];
                        starts.Add(task.Function, sites);
                    }

                    sites.Add((owner.Name, inTest));
                }
            }
        }

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreFunction any in program.Functions.Concat(program.Tests))
        {
            foreach (CoreExpression expression in CoreWalk.Expressions(any.Body))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (expression is CoreFunctionValue value && !operands.Contains(value))
                {
                    referenced.Add(value.Function);
                }
            }
        }

        foreach ((string task, List<(string Owner, bool InTest)> sites) in starts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sites is not [var only] || string.Equals(only.Owner, task, StringComparison.Ordinal)
                || referenced.Contains(task) || program.FindFunction(task) is not { } lifted || !CanInline(lifted))
            {
                continue;
            }

            if (!only.InTest && (lifted.Parameters.Count == 1 || Verifier.RangeFitsOf(lifted).Any() || CallsMeasured(program, lifted)))
            {
                inlinedOwners.Add(task, only.Owner);
            }
            else
            {
                valueOnly.Add(task);
            }
        }
    }

    public static ParallelTasks Of(CoreProgram program, CancellationToken cancellationToken = default) =>
        Known.TryGetValue(program, out ParallelTasks? tasks)
            ? tasks
            : Known.GetValue(program, p => new ParallelTasks(p, cancellationToken));

    public bool IsInlined(string function) => inlinedOwners.ContainsKey(function);

    public bool IsValueOnly(string function) => valueOnly.Contains(function);

    public string? OwnerOf(string function) => inlinedOwners.GetValueOrDefault(function);

    public bool SkipsWalk(string function, IEnumerable<FunctionSummary> walked) =>
        inlinedOwners.TryGetValue(function, out string? owner)
        && walked.Any(s => s.TooComplex is null && string.Equals(s.Name, owner, StringComparison.Ordinal));

    public IEnumerable<CoreFunction> WalkOrder(IEnumerable<CoreFunction> functions)
    {
        var all = functions.ToList();
        return all.Where(f => !IsInlined(f.Name)).Concat(all.Where(f => IsInlined(f.Name)));
    }

    private static bool CallsMeasured(CoreProgram program, CoreFunction lifted) =>
        CoreWalk.Expressions(lifted.Body).OfType<CoreCall>().Any(c => program.FindFunction(c.Function) is { Decreases: not null });

    private static bool CanInline(CoreFunction lifted)
    {
        if (lifted.IsLemma || lifted.IsSequence || lifted.Promises.Count > 0 || lifted.Decreases is not null || lifted.Parameters.Count > 1
            || lifted.Parameters.Any(static p => p.Type.Kind != CoreTypeKind.Captures) || lifted.Body.Count == 0 || lifted.EntryChecks.Count > 0)
        {
            return false;
        }

        for (int i = 0; i < lifted.Body.Count; i++)
        {
            bool last = i == lifted.Body.Count - 1;
            bool fits = lifted.Body[i] switch
            {
                CoreSet or CoreDo => !last,
                CoreCheck { Kind: CoreCheckKind.Requires or CoreCheckKind.Present or CoreCheckKind.RangeRule } => !last,
                CoreJump { Kind: CoreJumpKind.Return } => last,
                _ => false,
            };
            if (!fits)
            {
                return false;
            }
        }

        return !CoreWalk.Expressions(lifted.Body).Any(static e => e is CorePrimitive { Operation: CoreOperation.TaskStart });
    }
}

internal sealed partial class Walker
{
    private readonly Dictionary<int, StartedItem> startedItems = [];

    private readonly HashSet<Formula> pendingItemFacts = new(ReferenceEqualityComparer.Instance);

    private ParallelTasks? parallelTasks;

    private ParallelTasks Tasks => parallelTasks ??= ParallelTasks.Of(program, facts.CancellationToken);

    private readonly Dictionary<Term, ParallelList> parallelLists = [];

    private void FinishParallelLoop(CoreLoop loop, PathState path)
    {
        if (loop.Parallel is not { } parallel
            || Read(parallel.Source, null, path) is not ListSym source
            || Read(parallel.Output, null, path) is not ListSym output)
        {
            return;
        }

        path.Assume(Formula.Equal(output.Length, source.Length));
        if (parallel is { Task: { } task, Item: { } item }
            && (Tasks.IsInlined(task.Function) || Tasks.IsValueOnly(task.Function))
            && program.FindFunction(task.Function) is { } lifted)
        {
            parallelLists.Add(output.List, new ParallelList(source, item, task, lifted, path.Locals));
        }
    }

    private Sym? ParallelItemAt(ListSym list, Term index, Formula inside, PathState path, bool promise)
    {
        if (!parallelLists.TryGetValue(list.List, out ParallelList? mapped))
        {
            return null;
        }

        PathState probe = path.Copy();
        probe.Assume(inside);
        int known = probe.Facts.Count;
        int found = Found.Count;
        PromiseSite? outerChecking = checking;
        List<Formula>? outerGuards = guards;
        checking = null;
        guards = null;
        try
        {
            Sym item = ReadListItem(mapped.Source, index, probe, promise: false);
            probe.Locals = mapped.Locals.SetItem(mapped.Item.Index, item);
            List<Sym>? captured = TaskArguments(mapped.Task, null, probe, promise: false);
            if (captured is null)
            {
                return null;
            }

            probe.Locals = ImmutableDictionary<int, Sym>.Empty;
            Sym? result = RunItem(mapped.Function, captured, probe, completed: true);
            if (result is not null)
            {
                foreach (Formula fact in probe.Facts.Skip(known))
                {
                    path.Assume(promise ? Formula.IfThen(inside, fact) : fact);
                }
            }

            return result;
        }
        finally
        {
            checking = outerChecking;
            guards = outerGuards;
            Found.RemoveRange(found, Found.Count - found);
        }
    }

    private sealed record ParallelList(ListSym Source, CoreLocal Item, CoreFunctionValue Task, CoreFunction Function, ImmutableDictionary<int, Sym> Locals);

    private OpaqueSym StartTask(CorePrimitive start, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var handle = new OpaqueSym(++opaque, start.Type);
        if (promise || start.Arguments is not [CoreFunctionValue task] || program.FindFunction(task.Function) is not { } lifted)
        {
            return handle;
        }

        bool checks = Tasks.IsInlined(task.Function);
        if (!checks && !Tasks.IsValueOnly(task.Function))
        {
            return handle;
        }

        if (TaskArguments(task, scope, path, promise) is not { } captured)
        {
            return handle;
        }

        ImmutableList<Formula> before = path.Facts;
        ImmutableDictionary<int, Sym> outerLocals = path.Locals;
        ImmutableList<Formula> seen = pendingItemFacts.Count == 0
            ? before
            : [.. before.Where(f => !pendingItemFacts.Contains(f))];
        path.Facts = seen;
        path.Locals = ImmutableDictionary<int, Sym>.Empty;
        Sym? value = null;
        int found = Found.Count;
        try
        {
            value = RunItem(lifted, captured, path);
        }
        finally
        {
            if (!checks && Found.Count > found)
            {
                Found.RemoveRange(found, Found.Count - found);
            }

            List<Formula> added = [.. path.Facts.Skip(seen.Count)];
            path.Locals = outerLocals;
            path.Facts = before.AddRange(added);
            pendingItemFacts.UnionWith(added);
            if (value is not null)
            {
                startedItems[handle.Id] = new StartedItem(value, added);
            }
        }

        return handle;
    }

    private List<Sym>? TaskArguments(CoreFunctionValue task, Dictionary<int, Sym>? scope, PathState path, bool promise) =>
        task.Captures switch
        {
            CorePrimitive { Operation: CoreOperation.CaptureMake } made => [.. made.Arguments.Select(part => Eval(part, scope, path, promise))],
            null => [],
            _ => null,
        };

    private Sym? RunItem(CoreFunction lifted, List<Sym> captured, PathState path, bool completed = false)
    {
        var unused = new Continuation(new EndFrame(), null);
        foreach (CoreStatement statement in lifted.Body)
        {
            switch (statement)
            {
                case CoreSet { Value: CorePrimitive { Operation: CoreOperation.CaptureGet, Arguments: [CoreRead, CoreConstant { Value: long at }] } } take
                    when at >= 0 && at < captured.Count:
                    path.Locals = path.Locals.SetItem(take.Local.Index, captured[(int)at]);
                    break;
                case CoreSet { Value: CorePrimitive { Operation: CoreOperation.CaptureGet } }:
                    return null;
                case CoreJump { Kind: CoreJumpKind.Return } jump:
                    return jump.Value is null ? NothingSym.Value : Eval(jump.Value, null, path, promise: false);
                case CoreCheck check when completed:
                    path.Assume(Truth(check.Condition, null, path, promise: false));
                    break;
                default:
                    Execute(statement, path, unused);
                    break;
            }
        }

        return null;
    }

    private Sym AwaitStarted(CoreAwait awaited, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        Sym handle = Eval(awaited.Call, scope, path, promise);
        if (handle is OpaqueSym started && startedItems.TryGetValue(started.Id, out StartedItem? item))
        {
            pendingItemFacts.ExceptWith(item.Facts);
            return item.Value;
        }

        return Limited(Limits.Unknown, awaited.Type, "value", path);
    }

    private sealed record StartedItem(Sym Value, IReadOnlyList<Formula> Facts);
}
