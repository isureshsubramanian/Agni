using Agni.Core;
using Agni.Obligations;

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

        bool dotnetMayImplement = program.Interfaces.Any(static i => i.IsPublic);
        var waysOut = new List<string>();
        var uncheckedWaysIn = new List<string>();
        foreach (CoreFunction function in program.Functions.Where(static f => f.IsPublic))
        {
            waysOut.Add(function.Name);
            if (dotnetMayImplement || !EntryChecksEverything(function, program))
            {
                uncheckedWaysIn.Add(function.Name);
            }
        }

        foreach (CoreRangeType range in program.RangeTypes.Where(static r => r.IsPublic))
        {
            waysOut.Add(range.Helper);
            uncheckedWaysIn.Add(range.Helper);
        }

        foreach (string implementation in program.InterfaceImplementations.Values)
        {
            waysOut.Add(implementation);
            uncheckedWaysIn.Add(implementation);
        }

        if (CoreForeignTargets.Of(program).Any(static target => target.ParameterTypes.Any(static p => p.Kind == CoreTypeKind.Function)))
        {
            uncheckedWaysIn.AddRange(allValues);
        }

        foreach (string name in Reach(waysOut, uses, allValues))
        {
            if (uses.TryGetValue(name, out Uses? found))
            {
                uncheckedWaysIn.AddRange(found.Values);
            }
        }

        return Reach(uncheckedWaysIn, uses, allValues);
    }

    public static IReadOnlySet<string> InCallCycles(CoreProgram program) => CallCycles.Find(Edges(program));

    public static IReadOnlyDictionary<string, List<string>> Edges(CoreProgram program)
    {
        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var uses = program.Functions.ToDictionary(static f => f.Name, Collect, StringComparer.Ordinal);
        var allValues = new HashSet<string>(uses.Values.SelectMany(static u => u.Values), StringComparer.Ordinal);
        var producers = new HashSet<string>(program.Functions.Where(static f => f.IsSequence).Select(static f => f.Name), StringComparer.Ordinal);
        foreach ((string name, Uses found) in uses)
        {
            IEnumerable<string> next = found.Calls.Concat(found.Values).Concat(found.NamedCalls.SelectMany(call => PackageCallbacks.Of(program).From(call)));
            if (found.CallsValue)
            {
                next = next.Concat(allValues);
            }

            if (found.CallsInterface)
            {
                next = next.Concat(program.InterfaceImplementations.Values);
            }

            if (found.Sequences.Any(s => s is not CoreCall call || !producers.Contains(call.Function)))
            {
                next = next.Concat(producers);
            }

            edges[name] = [.. next.Where(uses.ContainsKey).Distinct(StringComparer.Ordinal)];
        }

        return edges;
    }

    public static IReadOnlySet<string> ReachableFromDotNet(CoreProgram program)
    {
        return new HashSet<string>(
            program.InterfaceImplementations.Where(p => !program.LibraryTypes.ContainsKey(p.Key.Record)).Select(static p => p.Value),
            StringComparer.Ordinal);
    }

    public static (IReadOnlyList<string> Next, bool TestParts, bool StartsServer) WebTests(CoreFunction function)
    {
        Uses uses = Collect(function);
        return ([.. uses.Calls, .. uses.Values], uses.TestParts, uses.StartsServer);
    }

    private static HashSet<string> Reach(IEnumerable<string> roots, Dictionary<string, Uses> uses, HashSet<string> allValues)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>(roots);
        bool valuesAdded = false;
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

    private static bool EntryChecksEverything(CoreFunction function, CoreProgram program) =>
        function.Kind == CoreFunctionKind.Function && !function.IsLemma && !function.IsPromise
        && function.Parameters.All(p => p.Kind != CoreLocalKind.MutParameter
            && !MayChangeAfterEntry(p.Type, program, new HashSet<string>(StringComparer.Ordinal)));

    private static bool MayChangeAfterEntry(CoreType type, CoreProgram program, HashSet<string> seen)
    {
        if (type.Kind is CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set or CoreTypeKind.Seq or CoreTypeKind.Interface)
        {
            return true;
        }

        if (type.Arguments.Any(a => MayChangeAfterEntry(a, program, seen)))
        {
            return true;
        }

        if (type.Kind is not (CoreTypeKind.Record or CoreTypeKind.Choice) || !seen.Add(type.Name))
        {
            return false;
        }

        if (program.FindDataType(type.Name) is not { } data)
        {
            return true;
        }

        return data.IsKeeper
            || program.ProvidedInterfaces.ContainsKey(data.Name)
            || (data.GenericDefinition is { } definition && program.ProvidedInterfaces.ContainsKey(definition))
            || data.Cases.SelectMany(static c => c.Fields).Any(f => MayChangeAfterEntry(f.Type, program, seen));
    }

    private sealed record Uses(HashSet<string> Calls, HashSet<string> Values, bool CallsValue, bool CallsInterface, List<CoreExpression> Sequences, List<CoreCall> NamedCalls)
    {
        public bool TestParts { get; init; }

        public bool StartsServer { get; init; }
    }

    private static Uses Collect(CoreFunction function)
    {
        var calls = new HashSet<string>(StringComparer.Ordinal);
        var values = new HashSet<string>(StringComparer.Ordinal);
        bool callsValue = false;
        bool callsInterface = false;
        foreach (CorePromise promise in function.Promises)
        {
            calls.Add(promise.Helper);
        }

        if (function.Decreases is { } decreases)
        {
            calls.Add(decreases.Helper);
        }

        var expressions = new List<CoreExpression>();
        var sequences = new List<CoreExpression>();
        var namedCalls = new List<CoreCall>();
        Statements(function.EntryChecks, expressions, calls, sequences);
        Statements(function.SequenceEntryChecks, expressions, calls, sequences);
        Statements(function.Body, expressions, calls, sequences);
        var pending = new Stack<CoreExpression>(expressions);
        bool testParts = false;
        bool startsServer = false;
        while (pending.Count > 0)
        {
            CoreExpression expression = pending.Pop();
            IEnumerable<CoreExpression> parts = [];
            testParts |= CoreWebTests.IsTestType(expression.Type);
            switch (expression)
            {
                case CoreCall call:
                    calls.Add(call.Function);
                    namedCalls.Add(call);
                    parts = call.Arguments;
                    break;
                case CoreInterfaceCall dispatch:
                    callsInterface = true;
                    parts = [dispatch.Target, .. dispatch.Arguments];
                    break;
                case CoreFunctionValue value:
                    values.Add(value.Function);
                    parts = value.Captures is { } captures ? [captures] : [];
                    break;
                case CorePrimitive primitive:
                    callsValue |= primitive.Operation == CoreOperation.CallValue;
                    testParts |= CoreWebTests.Has(primitive.Operation);
                    startsServer |= primitive.Operation == CoreOperation.WebTestServer;
                    parts = primitive.Arguments;
                    if (primitive.Operation == CoreOperation.SequenceToList)
                    {
                        sequences.Add(primitive.Arguments[0]);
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
                case CoreDatabaseCall database:
                    parts = database.Parts;
                    break;
                case CoreDatabaseValue database:
                    parts = database.Arguments;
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

        return new Uses(calls, values, callsValue, callsInterface, sequences, namedCalls) { TestParts = testParts, StartsServer = startsServer };
    }

    private static void Statements(IEnumerable<CoreStatement> statements, List<CoreExpression> expressions, HashSet<string> calls, List<CoreExpression> sequences)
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
                    Statements(choice.Then, expressions, calls, sequences);
                    Statements(choice.Else, expressions, calls, sequences);
                    break;
                case CoreYield item:
                    expressions.Add(item.Value);
                    break;
                case CoreSequenceLoop loop:
                    expressions.Add(loop.Source);
                    sequences.Add(loop.Source);
                    Statements(loop.Before, expressions, calls, sequences);
                    Statements(loop.Body, expressions, calls, sequences);
                    break;
                case CoreLoop loop:
                    expressions.Add(loop.Condition);
                    Statements(loop.Before, expressions, calls, sequences);
                    Statements(loop.Body, expressions, calls, sequences);
                    Statements(loop.Next, expressions, calls, sequences);
                    foreach (CoreLoopPromise promise in loop.Promises)
                    {
                        calls.Add(promise.Helper);
                        expressions.AddRange(promise.Arguments);
                    }

                    if (loop.Quantifier is { } quantifier)
                    {
                        Statements(quantifier.BodyPrelude, expressions, calls, sequences);
                        expressions.Add(quantifier.Body);
                    }

                    break;
                default:
                    break;
            }
        }
    }
}
