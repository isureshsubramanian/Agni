using Agni.Core;

namespace Agni.Obligations;

internal static class CoreWalk
{
    public static IEnumerable<CoreStatement> Statements(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            yield return statement;
            IEnumerable<CoreStatement> inner = statement switch
            {
                CoreIf choice => Statements(choice.Then.Concat(choice.Else)),
                CoreSequenceLoop loop => Statements(loop.Before.Concat(loop.Body)),
                CoreLoop loop => Statements(loop.Before.Concat(loop.Body).Concat(loop.Next)),
                CoreProof proof => Statements(proof.Steps),
                _ => [],
            };
            foreach (CoreStatement nested in inner)
            {
                yield return nested;
            }
        }
    }

    public static IEnumerable<CoreExpression> Expressions(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in Statements(statements))
        {
            if (statement is CoreProof proof)
            {
                foreach (CoreExpression part in ProofSteps.Parts(proof).SelectMany(Within))
                {
                    yield return part;
                }

                continue;
            }

            CoreExpression? top = statement switch
            {
                CoreSet set => set.Value,
                CoreDo effect => effect.Value,
                CoreIf choice => choice.Condition,
                CoreYield item => item.Value,
                CoreSequenceLoop loop => loop.Source,
                CoreLoop loop => loop.Condition,
                CoreJump jump => jump.Value,
                CoreCheck check => check.Condition,
                _ => null,
            };
            if (top is null)
            {
                continue;
            }

            foreach (CoreExpression expression in Within(top))
            {
                yield return expression;
            }
        }
    }

    public static IEnumerable<CoreExpression> Within(CoreExpression expression)
    {
        var pending = new Stack<CoreExpression>();
        pending.Push(expression);
        while (pending.TryPop(out CoreExpression? next))
        {
            yield return next;
            IReadOnlyList<CoreExpression> parts = next switch
            {
                CorePrimitive primitive => primitive.Arguments,
                CoreInterfaceCall call => [call.Target, .. call.Arguments],
                CoreCall call => call.Arguments,
                CoreChoose choose => [choose.Condition, choose.WhenTrue, choose.WhenFalse],
                CoreConstruct construct => construct.Fields,
                CoreIsCase isCase => [isCase.Value],
                CoreGetField field => [field.Value],
                CoreForeignCall foreign => foreign.Arguments,
                CoreAwait awaited => [awaited.Call],
                CoreDatabaseCall call => DatabaseUse.Parts(call),
                CoreDatabaseValue value => value.Arguments,
                CoreFunctionValue { Captures: { } captures } => [captures],
                _ => [],
            };
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                pending.Push(parts[i]);
            }
        }
    }

    public static IEnumerable<CoreLoopPromise> LoopPromises(IEnumerable<CoreStatement> body) =>
        Statements(body).SelectMany(static statement => statement switch
        {
            CoreLoop loop => loop.Promises,
            CoreSequenceLoop loop => loop.Promises,
            _ => [],
        });

    public static IEnumerable<string> MeasureHelpers(CoreFunction function) =>
        LoopPromises(function.Body).Append(function.Decreases).OfType<CoreLoopPromise>().Where(static p => !p.IsInvariant).Select(static p => p.Helper);

    public static HashSet<int> Changed(CoreLoop loop)
    {
        var changed = new HashSet<int>();
        IReadOnlyList<CoreStatement> all = [.. loop.Before, .. loop.Body, .. loop.Next];
        foreach (CoreStatement statement in Statements(all))
        {
            if (statement is CoreSet { Value: not SequenceItem } set)
            {
                changed.Add(set.Local.Index);
            }
        }

        foreach (CoreExpression expression in Expressions(all).Concat(Within(loop.Condition)))
        {
            if (expression is CoreRef reference)
            {
                changed.Add(reference.Local.Index);
            }
        }

        return changed;
    }

    public static IEnumerable<string> Callees(CoreProgram program, CoreExpression expression) => expression switch
    {
        CoreCall call => ThroughInterfaces(program, call).Prepend(call.Function),
        _ => ThroughInterfaces(program, expression),
    };

    public static IEnumerable<string> ThroughInterfaces(CoreProgram program, CoreExpression expression) => expression is CoreInterfaceCall call
        ? Providers(program, call).Concat(PackageCallbacks.Of(program).From(call))
        : PackageCallbacks.Of(program).From(expression);

    private static IEnumerable<string> Providers(CoreProgram program, CoreInterfaceCall call) =>
        program.InterfaceImplementations.Where(pair => string.Equals(pair.Key.Interface, call.Interface, StringComparison.Ordinal)
            && string.Equals(pair.Key.Member, call.Member, StringComparison.Ordinal)).Select(static pair => pair.Value);

    public static bool IsPromiseHelper(string name) =>
        name.Contains("$requires$", StringComparison.Ordinal) || name.Contains("$ensures$", StringComparison.Ordinal)
        || name.Contains("$invariant$", StringComparison.Ordinal) || name.Contains("$decreases$", StringComparison.Ordinal);
}

internal sealed class ProgramFacts
{
    private readonly CoreProgram program;

    private readonly Dictionary<string, HashSet<string>> calls = new(StringComparer.Ordinal);

    private readonly Dictionary<string, HashSet<string>> throughInterfaces = new(StringComparer.Ordinal);

    private readonly Lazy<HashSet<string>> interfaceCircles;

    private readonly Dictionary<string, bool> usesFunctions = new(StringComparer.Ordinal);

    private readonly HashSet<string> unsteady = new(StringComparer.Ordinal);

    private HashSet<string>? valueCircles;

    private readonly HashSet<string> twinSafety = new(StringComparer.Ordinal);


    public CancellationToken CancellationToken { get; }

    public ProgramFacts(CoreProgram program, CancellationToken cancellationToken = default)
    {
        this.program = program;
        CancellationToken = cancellationToken;
        interfaceCircles = new Lazy<HashSet<string>>(FindInterfaceCircles);
        foreach (CoreFunction function in program.Functions)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var called = new HashSet<string>(StringComparer.Ordinal);
            var provided = new HashSet<string>(StringComparer.Ordinal);
            bool steady = function.Library is null && !function.IsAsync && !function.IsSequence
                && !CoreWalk.Statements(function.Body).Any(static s => s is CoreSequenceLoop);
            foreach (CoreExpression expression in CoreWalk.Expressions(function.Body))
            {
                CancellationToken.ThrowIfCancellationRequested();
                switch (expression)
                {
                    case CoreCall call:
                        called.Add(call.Function);
                        provided.UnionWith(CoreWalk.ThroughInterfaces(program, call));
                        break;
                    case CoreFunctionValue value:
                        called.Add(value.Function);
                        break;
                    case CorePrimitive { Operation: CoreOperation.CallValue or CoreOperation.SequenceToList or CoreOperation.KeeperMake
                        or CoreOperation.KeeperGet or CoreOperation.KeeperSet or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave or CoreOperation.WebNow or CoreOperation.SettingsValue or CoreOperation.WebCall or CoreOperation.FilesKeep or CoreOperation.FilesRemove
                        or CoreOperation.WebTestServer or CoreOperation.WebTestVisitor or CoreOperation.WebTestPretend or CoreOperation.WebTestSend }:
                    case CoreForeignCall or CoreAwait or CoreDatabaseCall or CoreDatabaseValue:
                        steady = false;
                        break;
                    case CoreInterfaceCall through:
                        provided.UnionWith(CoreWalk.ThroughInterfaces(program, through));
                        steady = false;
                        break;
                    default:
                        break;
                }
            }

            calls[function.Name] = called;
            if (provided.Count > 0)
            {
                throughInterfaces[function.Name] = provided;
            }

            if (!steady)
            {
                unsteady.Add(function.Name);
            }
        }

        if (program.Modules is { Refinements.Count: > 0 })
        {
            var pending = new Stack<string>();
            foreach (CoreFunction function in program.Functions)
            {
                CancellationToken.ThrowIfCancellationRequested();
                if (TwinPromises.SimpleOf(program, function) is { } simple)
                {
                    pending.Push(function.Name);
                    pending.Push(simple.Name);
                }
            }

            while (pending.TryPop(out string? next))
            {
                CancellationToken.ThrowIfCancellationRequested();
                if (twinSafety.Add(next) && calls.TryGetValue(next, out HashSet<string>? callees))
                {
                    foreach (string callee in callees)
                    {
                        pending.Push(callee);
                    }
                }
            }
        }

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach ((string name, HashSet<string> called) in calls)
            {
                CancellationToken.ThrowIfCancellationRequested();
                if (!unsteady.Contains(name) && called.Overlaps(unsteady))
                {
                    unsteady.Add(name);
                    grew = true;
                }
            }
        }
    }

    public bool UsesFunctions(CoreFunction lemma)
    {
        if (usesFunctions.TryGetValue(lemma.Name, out bool known))
        {
            return known;
        }

        var rules = program.RangeTypes.Select(static r => r.Helper).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([lemma.Name]);
        bool uses = false;
        while (!uses && pending.TryPop(out string? name))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(name) || CoreDataNames.IsHelper(name) || name.StartsWith(CoreCollectionNames.ContainsPrefix, StringComparison.Ordinal)
                || Find(name) is not { } function)
            {
                continue;
            }

            uses = !function.IsLemma && !CoreWalk.IsPromiseHelper(name) && !rules.Contains(name);
            HashSet<string> apart = RulesApartFromInputs(function, rules);
            foreach (string next in Needs(function).Where(n => !apart.Contains(n)))
            {
                pending.Push(next);
            }
        }

        usesFunctions[lemma.Name] = uses;
        return uses;
    }

    private static HashSet<string> RulesApartFromInputs(CoreFunction function, HashSet<string> rules)
    {
        var calls = CoreWalk.Expressions(function.Body).OfType<CoreCall>().Where(c => rules.Contains(c.Function)).ToList();
        var apart = calls.Select(static c => c.Function).ToHashSet(StringComparer.Ordinal);
        if (apart.Count == 0)
        {
            return apart;
        }

        var fromInputs = function.Parameters.Select(static p => p.Index).ToHashSet();
        var sets = CoreWalk.Statements(function.Body).OfType<CoreSet>().ToList();
        while (sets.Any(s => ReadsInputs(s.Value) && fromInputs.Add(s.Local.Index)))
        {
        }

        apart.ExceptWith(calls.Where(ReadsInputs).Select(static c => c.Function));
        return apart;

        bool ReadsInputs(CoreExpression value) => CoreWalk.Within(value).Any(part => part switch
        {
            CoreConstant or CorePrimitive or CoreCall or CoreChoose or CoreConstruct or CoreIsCase or CoreGetField => false,
            CoreRead read => fromInputs.Contains(read.Local.Index),
            _ => true,
        });
    }

    public IEnumerable<string> Needs(CoreFunction function) =>
        (calls.GetValueOrDefault(function.Name) ?? [])
            .Concat(function.Promises.Concat(function.InheritedPromises).Select(static p => p.Helper))
            .Concat(CoreWalk.LoopPromises(function.Body).Select(static p => p.Helper))
            .Concat(function.Decreases is { } decreases ? [decreases.Helper] : []);

    public bool Needs(string function, string other)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([function]);
        while (pending.TryPop(out string? name))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(name, other, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(name) && Find(name) is { } found)
            {
                foreach (string next in Needs(found).Concat(throughInterfaces.GetValueOrDefault(name) ?? []))
                {
                    pending.Push(next);
                }
            }
        }

        return false;
    }

    public bool ChecksTwinSafety(string function) => twinSafety.Contains(function);

    public bool IsSteady(string function) => !unsteady.Contains(function);

    public bool CallsItself(string function) => Reaches(function, function);

    public bool InCircle(string function, string other) => Reaches(function, other) && Reaches(other, function);

    public IEnumerable<string> Circle(string function) =>
        calls.Keys.Where(other => !string.Equals(other, function, StringComparison.Ordinal) && InCircle(function, other));

    private string? HelperInCircle(string function)
    {
        var others = OrdinaryReach(function).Where(name => !string.Equals(name, function, StringComparison.Ordinal)
            && OrdinaryReach(name).Contains(function)).ToList();
        if (others.Count > 0 && others.Append(function).Any(name => !IsWalkedTask(name) && Find(name) is not { Decreases: not null }))
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { function };
        var pending = new Queue<string>([function]);
        while (pending.TryDequeue(out string? name))
        {
            CancellationToken.ThrowIfCancellationRequested();
            foreach (string next in Next(name).Where(seen.Add))
            {
                if (HasNoDecreases(next) && Reaches(next, function))
                {
                    return next;
                }

                pending.Enqueue(next);
            }
        }

        return null;
    }

    private HashSet<string> OrdinaryReach(string function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(Next(function));
        while (pending.TryPop(out string? name))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (!HasNoDecreases(name) && seen.Add(name))
            {
                foreach (string callee in Next(name))
                {
                    pending.Push(callee);
                }
            }
        }

        return seen;
    }

    private bool HasNoDecreases(string name) =>
        CoreWalk.IsPromiseHelper(name) || (name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal) && !IsWalkedTask(name));

    public bool IsWalkedTask(string name) => ParallelTasks.Of(program, CancellationToken).IsInlined(name);

    public CoreFunction? TaskOwner(string name) =>
        ParallelTasks.Of(program, CancellationToken).OwnerOf(name) is { } owner ? Find(owner) : null;

    public bool ComesBackThroughValue(string function)
    {
        valueCircles ??= FindValueCircles();
        return valueCircles.Contains(function);
    }

    private HashSet<string> FindValueCircles()
    {
        (List<(string Caller, CoreType Type)> callers, List<(string Target, CoreType Type)> targets) = FindValueCalls();
        var next = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var previous = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string caller in calls.Keys.Concat(throughInterfaces.Keys).Distinct(StringComparer.Ordinal))
        {
            foreach (string callee in Next(caller))
            {
                Join(caller, callee);
            }
        }

        var jumps = new HashSet<(string Caller, string Target)>();
        foreach ((string caller, CoreType called) in callers)
        {
            CancellationToken.ThrowIfCancellationRequested();
            foreach ((string target, _) in targets.Where(t => MayBeSame(called, t.Type)))
            {
                if (jumps.Add((caller, target)))
                {
                    Join(caller, target);
                }
            }
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (IGrouping<string, (string Caller, string Target)> group in jumps.GroupBy(static jump => jump.Target, StringComparer.Ordinal))
        {
            HashSet<string> forward = Spread([group.Key], name => next.GetValueOrDefault(name) ?? []);
            string[] back = [.. group.Select(static jump => jump.Caller).Where(forward.Contains)];
            if (back.Length > 0)
            {
                forward.IntersectWith(Spread(back, name => previous.GetValueOrDefault(name) ?? []));
                found.UnionWith(forward);
            }
        }

        return found;

        void Join(string caller, string callee)
        {
            Of(next, caller).Add(callee);
            Of(previous, callee).Add(caller);
        }

        static HashSet<string> Of(Dictionary<string, HashSet<string>> edges, string name)
        {
            if (!edges.TryGetValue(name, out HashSet<string>? known))
            {
                known = new HashSet<string>(StringComparer.Ordinal);
                edges.Add(name, known);
            }

            return known;
        }
    }

    private static bool MayBeSame(CoreType left, CoreType right)
    {
        if (Group(left.Kind) is not { } one || Group(right.Kind) is not { } other)
        {
            return true;
        }

        return one == other
            && (left.Kind != CoreTypeKind.Function
                || (left.Arguments.Count == right.Arguments.Count && left.Arguments.Zip(right.Arguments).All(static pair => MayBeSame(pair.First, pair.Second))));

        static int? Group(CoreTypeKind kind) => kind switch
        {
            CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Byte => 1,
            CoreTypeKind.Bool => 2,
            CoreTypeKind.Text => 3,
            CoreTypeKind.List => 4,
            CoreTypeKind.Map => 5,
            CoreTypeKind.Set => 6,
            CoreTypeKind.Function => 7,
            _ => null,
        };
    }

    private HashSet<string> Spread(IEnumerable<string> starts, Func<string, IEnumerable<string>> next)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(starts);
        while (pending.TryPop(out string? name))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (seen.Add(name))
            {
                foreach (string more in next(name))
                {
                    pending.Push(more);
                }
            }
        }

        return seen;
    }

    private (List<(string Caller, CoreType Type)> Callers, List<(string Target, CoreType Type)> Targets) FindValueCalls()
    {
        var tasks = new HashSet<CoreFunctionValue>(ReferenceEqualityComparer.Instance);
        var callers = new List<(string Caller, CoreType Type)>();
        var targets = new List<(string Target, CoreType Type)>();
        foreach (CoreFunction function in program.Functions.Concat(program.Tests))
        {
            CancellationToken.ThrowIfCancellationRequested();
            var expressions = CoreWalk.Expressions(function.Body).ToList();
            callers.AddRange(expressions.OfType<CorePrimitive>().Where(static p => p.Operation == CoreOperation.CallValue)
                .Select(p => (function.Name, p.Arguments[0].Type)));
            tasks.UnionWith(expressions.OfType<CorePrimitive>().Where(static p => p.Operation == CoreOperation.TaskStart)
                .SelectMany(static p => p.Arguments).OfType<CoreFunctionValue>());
            targets.AddRange(expressions.OfType<CoreFunctionValue>().Where(v => !tasks.Contains(v)).Select(static v => (v.Function, v.Type)));
        }

        return (callers, targets);
    }

    public string? ThroughHelper(string function)
    {
        if (HelperInCircle(function) is not { } helper)
        {
            return null;
        }

        string shown = program.ShownName(function);
        if (!CoreWalk.IsPromiseHelper(helper))
        {
            if (Find(helper) is { IsParallelTask: true } task)
            {
                return "the calls come back to " + shown + " through the parallel task on line "
                    + program.Locate(task.Span).Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ", which is too long for the prover to follow; write that task as one plain call, and work out its arguments before the parallel block";
            }

            return Find(helper) is { } inline
                ? "the calls come back to " + shown + " through the inline function on line "
                    + program.Locate(inline.Span).Line.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ", and an inline function cannot have a decreases line; call a named function with a decreases line instead"
                : null;
        }

        if (PromiseOf(helper) is not { } promise)
        {
            return null;
        }

        bool own = string.Equals(promise.Owner.Name, function, StringComparison.Ordinal);
        string name = program.ShownName(promise.Owner.Name);
        return "the calls come back to " + shown + " through " + (own ? "its own '" + promise.Text + "'" : "'" + promise.Text + "' of " + name)
            + ", and a decreases line does not cover the calls a promise makes; write that promise without a call that leads back to " + shown
            + (own ? string.Empty : ", or do without the call of " + name);
    }

    private (CoreFunction Owner, string Text)? PromiseOf(string helper)
    {
        foreach (CoreFunction owner in program.Functions)
        {
            string? text = owner.Promises.Concat(owner.InheritedPromises).Where(p => string.Equals(p.Helper, helper, StringComparison.Ordinal))
                .Select(static p => p.DisplayText ?? p.Text)
                .Concat(CoreWalk.LoopPromises(owner.Body).Where(p => string.Equals(p.Helper, helper, StringComparison.Ordinal)).Select(static p => p.Text))
                .FirstOrDefault();
            if (text is not null)
            {
                return (owner, string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
            }
        }

        return null;
    }

    public bool InInterfaceCircle(string function) => interfaceCircles.Value.Contains(function);

    private HashSet<string> FindInterfaceCircles()
    {
        var circles = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string caller, HashSet<string> providers) in throughInterfaces)
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (!circles.Contains(caller) && providers.Any(provider => string.Equals(provider, caller, StringComparison.Ordinal) || Reaches(provider, caller)))
            {
                circles.Add(caller);
                circles.UnionWith(Circle(caller));
            }
        }

        return circles;
    }

    private IEnumerable<string> Next(string function)
    {
        IEnumerable<string> direct = calls.GetValueOrDefault(function) ?? [];
        return throughInterfaces.TryGetValue(function, out HashSet<string>? providers) ? direct.Concat(providers) : direct;
    }

    private bool Reaches(string from, string to)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(Next(from));
        while (stack.Count > 0)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string next = stack.Pop();
            if (string.Equals(next, to, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(next))
            {
                foreach (string callee in Next(next))
                {
                    stack.Push(callee);
                }
            }
        }

        return false;
    }

    public CoreFunction? Find(string name) => program.FindFunction(name);

    public string DescribeCall(string caller, string callee)
    {
        if (CoreWalk.IsPromiseHelper(callee) && PromiseOf(callee) is { } promise)
        {
            string text = "'" + promise.Text + "'";
            return string.Equals(promise.Owner.Name, caller, StringComparison.Ordinal) ? "its own " + text : text + " of " + program.ShownName(promise.Owner.Name);
        }

        string name = program.ShownName(callee);
        if (!callee.StartsWith(CoreCollectionNames.ContainsPrefix, StringComparison.Ordinal))
        {
            return name;
        }

        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { caller };
        pending.Enqueue(caller);
        while (pending.TryDequeue(out string? next))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (Find(next) is not { } function)
            {
                continue;
            }

            foreach (CoreCall call in CoreWalk.Expressions(function.Body).OfType<CoreCall>())
            {
                if (string.Equals(call.Function, callee, StringComparison.Ordinal) && call.Span.Length > 0)
                {
                    string source = program.SourceAt(call.Span).Text.Substring(program.LocalOffset(call.Span.Start, call.Span), call.Span.Length);
                    return "'" + string.Join(" ", source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        + "' at " + Verifier.Where(program, call.Span);
                }

                if (seen.Add(call.Function))
                {
                    pending.Enqueue(call.Function);
                }
            }
        }

        return name;
    }

    public bool CallsItselfThroughOthers(string function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(Next(function).Where(c => !string.Equals(c, function, StringComparison.Ordinal)));
        while (stack.Count > 0)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string next = stack.Pop();
            if (string.Equals(next, function, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(next))
            {
                foreach (string callee in Next(next))
                {
                    stack.Push(callee);
                }
            }
        }

        return false;
    }

    public string? MayNotFinish(string function, Func<CoreFunction, bool> finishes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { function };
        var stack = new Stack<string>(calls.GetValueOrDefault(function) ?? []);
        while (stack.Count > 0)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string next = stack.Pop();
            if (!seen.Add(next) || CoreDataNames.IsHelper(next) || program.FindFunction(next) is not { } callee)
            {
                continue;
            }

            if (!finishes(callee))
            {
                return next;
            }

            foreach (string more in calls.GetValueOrDefault(next) ?? [])
            {
                stack.Push(more);
            }
        }

        return throughInterfaces.Count == 0 ? null : ReachedCircle(function);
    }

    private string? ReachedCircle(string function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { function };
        var stack = new Stack<string>(Next(function));
        while (stack.TryPop(out string? next))
        {
            CancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(next))
            {
                continue;
            }

            if (InInterfaceCircle(next) && !CoreWalk.IsPromiseHelper(next) && !CoreDataNames.IsHelper(next))
            {
                return next;
            }

            foreach (string more in Next(next))
            {
                stack.Push(more);
            }
        }

        return null;
    }

    public static bool MayHoldFloat(CoreProgram program, CoreType type) => MayHoldFloat(program, type, []);

    private static bool MayHoldFloat(CoreProgram program, CoreType type, HashSet<string> seen)
    {
        switch (type.Kind)
        {
            case CoreTypeKind.IntType or CoreTypeKind.Byte or CoreTypeKind.Bool or CoreTypeKind.Text or CoreTypeKind.Nothing:
                return false;
            case CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set:
                return type.Arguments.Count == 0 || type.Arguments.Any(a => MayHoldFloat(program, a, seen));
            case CoreTypeKind.Record or CoreTypeKind.Choice:
            {
                if (type.Arguments.Any(a => MayHoldFloat(program, a, seen)))
                {
                    return true;
                }

                if (!seen.Add(type.Name))
                {
                    return false;
                }

                if (program.FindDataType(type.Name) is not { } data)
                {
                    return true;
                }

                return data.Cases.SelectMany(static c => c.Fields).Any(f => MayHoldFloat(program, f.Type, seen));
            }

            default:
                return true;
        }
    }

    public bool Calls(string caller, string callee) =>
        calls.TryGetValue(caller, out HashSet<string>? called) && called.Contains(callee);
}
