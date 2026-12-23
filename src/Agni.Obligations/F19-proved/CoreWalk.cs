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

    public static bool IsPromiseHelper(string name) =>
        name.Contains("$requires$", StringComparison.Ordinal) || name.Contains("$ensures$", StringComparison.Ordinal)
        || name.Contains("$invariant$", StringComparison.Ordinal) || name.Contains("$decreases$", StringComparison.Ordinal);
}

internal sealed class ProgramFacts
{
    private readonly CoreProgram program;

    private readonly Dictionary<string, HashSet<string>> calls = new(StringComparer.Ordinal);

    private readonly HashSet<string> unsteady = new(StringComparer.Ordinal);

    private readonly HashSet<string> twinSafety = new(StringComparer.Ordinal);


    public CancellationToken CancellationToken { get; }

    public ProgramFacts(CoreProgram program, CancellationToken cancellationToken = default)
    {
        this.program = program;
        CancellationToken = cancellationToken;
        foreach (CoreFunction function in program.Functions)
        {
            CancellationToken.ThrowIfCancellationRequested();
            var called = new HashSet<string>(StringComparer.Ordinal);
            bool steady = function.Library is null && !function.IsAsync && !function.IsSequence
                && !CoreWalk.Statements(function.Body).Any(static s => s is CoreSequenceLoop);
            foreach (CoreExpression expression in CoreWalk.Expressions(function.Body))
            {
                CancellationToken.ThrowIfCancellationRequested();
                switch (expression)
                {
                    case CoreCall call:
                        called.Add(call.Function);
                        break;
                    case CoreFunctionValue value:
                        called.Add(value.Function);
                        break;
                    case CorePrimitive { Operation: CoreOperation.CallValue or CoreOperation.SequenceToList or CoreOperation.KeeperMake
                        or CoreOperation.KeeperGet or CoreOperation.KeeperSet or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave }:
                    case CoreForeignCall or CoreAwait or CoreInterfaceCall:
                        steady = false;
                        break;
                    default:
                        break;
                }
            }

            calls[function.Name] = called;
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

    public bool ChecksTwinSafety(string function) => twinSafety.Contains(function);

    public bool IsSteady(string function) => !unsteady.Contains(function);

    public bool CallsItself(string function) => Reaches(function, function);

    public bool InCircle(string function, string other) => Reaches(function, other) && Reaches(other, function);

    public IEnumerable<string> Circle(string function) =>
        calls.Keys.Where(other => !string.Equals(other, function, StringComparison.Ordinal) && InCircle(function, other));

    private bool Reaches(string from, string to)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(calls.GetValueOrDefault(from) ?? []);
        while (stack.Count > 0)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string next = stack.Pop();
            if (string.Equals(next, to, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(next) && calls.TryGetValue(next, out HashSet<string>? more))
            {
                foreach (string callee in more)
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
        var stack = new Stack<string>((calls.GetValueOrDefault(function) ?? []).Where(c => !string.Equals(c, function, StringComparison.Ordinal)));
        while (stack.Count > 0)
        {
            CancellationToken.ThrowIfCancellationRequested();
            string next = stack.Pop();
            if (string.Equals(next, function, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(next) && calls.TryGetValue(next, out HashSet<string>? more))
            {
                foreach (string callee in more)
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
