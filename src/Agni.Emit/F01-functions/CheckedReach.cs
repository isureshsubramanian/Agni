using Agni.Core;

namespace Agni.Emit;

internal static class CheckedReach
{
    public static IReadOnlySet<string> From(CoreProgram program)
    {
        var uses = new Dictionary<string, Uses>(StringComparer.Ordinal);
        var allValues = new HashSet<string>(StringComparer.Ordinal);
        foreach (CoreFunction function in program.Functions.Concat(program.Tests))
        {
            Uses found = Collect(function);
            uses[function.Name] = found;
            allValues.UnionWith(found.Values);
        }

        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>();
        foreach (CoreFunction function in program.Functions.Where(static f => f.IsPublic))
        {
            waiting.Push(function.Name);
        }

        foreach (CoreRangeType range in program.RangeTypes.Where(static r => r.IsPublic))
        {
            waiting.Push(range.Helper);
        }

        foreach (string implementation in program.InterfaceImplementations.Values)
        {
            waiting.Push(implementation);
        }

        bool valuesAdded = CoreForeignTargets.Of(program).Any(static target => target.ParameterTypes.Any(static p => p.Kind == CoreTypeKind.Function));
        if (valuesAdded)
        {
            foreach (string value in allValues)
            {
                waiting.Push(value);
            }
        }

        while (waiting.Count > 0)
        {
            string name = waiting.Pop();
            if (!reached.Add(name) || !uses.TryGetValue(name, out Uses? found))
            {
                continue;
            }

            foreach (string next in found.Calls.Concat(found.Values))
            {
                waiting.Push(next);
            }

            if (found.CallsValue && !valuesAdded)
            {
                valuesAdded = true;
                foreach (string value in allValues)
                {
                    waiting.Push(value);
                }
            }
        }

        return reached;
    }

    private sealed record Uses(HashSet<string> Calls, HashSet<string> Values, bool CallsValue);

    private static Uses Collect(CoreFunction function)
    {
        var calls = new HashSet<string>(StringComparer.Ordinal);
        var values = new HashSet<string>(StringComparer.Ordinal);
        bool callsValue = false;
        foreach (CorePromise promise in function.Promises)
        {
            calls.Add(promise.Helper);
        }

        if (function.Decreases is { } decreases)
        {
            calls.Add(decreases.Helper);
        }

        var expressions = new List<CoreExpression>();
        Statements(function.EntryChecks, expressions, calls);
        Statements(function.SequenceEntryChecks, expressions, calls);
        Statements(function.Body, expressions, calls);
        var pending = new Stack<CoreExpression>(expressions);
        while (pending.Count > 0)
        {
            CoreExpression expression = pending.Pop();
            IEnumerable<CoreExpression> parts = [];
            switch (expression)
            {
                case CoreCall call:
                    calls.Add(call.Function);
                    parts = call.Arguments;
                    break;
                case CoreInterfaceCall dispatch:
                    parts = [dispatch.Target, .. dispatch.Arguments];
                    break;
                case CoreFunctionValue value:
                    values.Add(value.Function);
                    parts = value.Captures is { } captures ? [captures] : [];
                    break;
                case CorePrimitive primitive:
                    callsValue |= primitive.Operation == CoreOperation.CallValue;
                    parts = primitive.Arguments;
                    if (primitive.ResultCheck is { } given)
                    {
                        var checks = new List<CoreExpression>();
                        Statements(given.Checks, checks, calls);
                        parts = [.. parts, .. checks];
                    }

                    break;
                case CoreChoose choose:
                    parts = [choose.Condition, choose.WhenTrue, choose.WhenFalse];
                    break;
                case CoreConstruct construct:
                    parts = construct.Fields;
                    break;
                case CoreIsCase isCase:
                    parts = [isCase.Value];
                    break;
                case CoreGetField field:
                    parts = [field.Value];
                    break;
                case CoreForeignCall foreign:
                    parts = foreign.Arguments;
                    break;
                case CoreAwait awaited:
                    parts = [awaited.Call];
                    break;
                default:
                    break;
            }

            foreach (CoreExpression part in parts)
            {
                pending.Push(part);
            }
        }

        return new Uses(calls, values, callsValue);
    }

    private static void Statements(IEnumerable<CoreStatement> statements, List<CoreExpression> expressions, HashSet<string> calls)
    {
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreSet set:
                    expressions.Add(set.Value);
                    break;
                case CoreDo effect:
                    expressions.Add(effect.Value);
                    break;
                case CoreJump { Value: { } value }:
                    expressions.Add(value);
                    break;
                case CoreCheck check:
                    expressions.Add(check.Condition);
                    break;
                case CoreIf choice:
                    expressions.Add(choice.Condition);
                    Statements(choice.Then, expressions, calls);
                    Statements(choice.Else, expressions, calls);
                    break;
                case CoreYield item:
                    expressions.Add(item.Value);
                    break;
                case CoreSequenceLoop loop:
                    expressions.Add(loop.Source);
                    Statements(loop.Before, expressions, calls);
                    Statements(loop.Body, expressions, calls);
                    break;
                case CoreLoop loop:
                    expressions.Add(loop.Condition);
                    Statements(loop.Before, expressions, calls);
                    Statements(loop.Body, expressions, calls);
                    Statements(loop.Next, expressions, calls);
                    foreach (CoreLoopPromise promise in loop.Promises)
                    {
                        calls.Add(promise.Helper);
                        expressions.AddRange(promise.Arguments);
                    }

                    if (loop.Quantifier is { } quantifier)
                    {
                        Statements(quantifier.BodyPrelude, expressions, calls);
                        expressions.Add(quantifier.Body);
                    }

                    break;
                default:
                    break;
            }
        }
    }
}
