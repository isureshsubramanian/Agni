using Agni.Core;

namespace Agni.Fallbacks;

internal sealed class ForeignReach
{
    private readonly Dictionary<string, CoreFunction> _functions;

    private readonly CoreProgram _program;
    private readonly Dictionary<string, (bool Direct, List<string> Calls)> _direct = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

    public ForeignReach(CoreProgram program)
    {
        _program = program;
        _functions = program.Functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
    }

    public bool Reaches(string name)
    {
        if (_known.TryGetValue(name, out bool known))
        {
            return known;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { name };
        var waiting = new Stack<string>();
        waiting.Push(name);
        bool reaches = false;
        while (waiting.Count > 0 && !reaches)
        {
            string next = waiting.Pop();
            if (_known.TryGetValue(next, out bool settled))
            {
                reaches = settled;
                continue;
            }

            if (!_functions.TryGetValue(next, out CoreFunction? function))
            {
                continue;
            }

            (bool direct, List<string> calls) = Direct(function);
            reaches = direct;
            foreach (string call in calls.Where(seen.Add))
            {
                waiting.Push(call);
            }
        }

        _known[name] = reaches;
        return reaches;
    }

    public bool ReachesFromTest(CoreFunction test)
    {
        var calls = new List<string>();
        return Walk(test.Body, calls) || calls.Any(Reaches);
    }

    private (bool Direct, List<string> Calls) Direct(CoreFunction function)
    {
        if (!_direct.TryGetValue(function.Name, out (bool Direct, List<string> Calls) found))
        {
            var calls = new List<string>();
            bool direct = Walk(function.EntryChecks.Concat(function.Body), calls);
            found = (direct, calls);
            _direct[function.Name] = found;
        }

        return found;
    }

    private bool Walk(IEnumerable<CoreStatement> statements, List<string> calls)
    {
        var waiting = new Stack<object>();
        PushAll(waiting, statements);
        while (waiting.Count > 0)
        {
            bool reaches = waiting.Pop() switch
            {
                CoreStatement statement => Statement(statement, waiting),
                CoreExpression expression => Expression(expression, waiting, calls),
                _ => true,
            };
            if (reaches)
            {
                return true;
            }
        }

        return false;
    }

    private static void PushAll(Stack<object> waiting, IEnumerable<object> items)
    {
        foreach (object item in items)
        {
            waiting.Push(item);
        }
    }

    private static bool Statement(CoreStatement statement, Stack<object> waiting)
    {
        switch (statement)
        {
            case CoreSet set:
                waiting.Push(set.Value);
                return false;
            case CoreDo run:
                waiting.Push(run.Value);
                return false;
            case CoreIf choice:
                waiting.Push(choice.Condition);
                PushAll(waiting, choice.Then);
                PushAll(waiting, choice.Else);
                return false;
            case CoreYield item:
                waiting.Push(item.Value);
                return false;
            case CoreSequenceLoop loop:
                waiting.Push(loop.Source);
                PushAll(waiting, loop.Before);
                PushAll(waiting, loop.Body);
                return false;
            case CoreLoop loop:
                PushAll(waiting, loop.Before);
                waiting.Push(loop.Condition);
                PushAll(waiting, loop.Body);
                PushAll(waiting, loop.Next);
                return false;
            case CoreJump jump:
                if (jump.Value is not null)
                {
                    waiting.Push(jump.Value);
                }

                return false;
            case CoreCheck check:
                waiting.Push(check.Condition);
                return false;
            case CoreProof:
                return false;
            default:
                return true;
        }
    }

    private bool Expression(CoreExpression expression, Stack<object> waiting, List<string> calls)
    {
        switch (expression)
        {
            case CoreForeignCall:
                return true;
            case CoreInterfaceCall dispatch:
                calls.AddRange(_program.InterfaceImplementations.Where(pair =>
                    pair.Key.Interface == dispatch.Interface && pair.Key.Member == dispatch.Member).Select(pair => pair.Value));
                waiting.Push(dispatch.Target);
                PushAll(waiting, dispatch.Arguments);
                return false;
            case CoreCall call:
                calls.Add(call.Function);
                PushAll(waiting, call.Arguments);
                return false;
            case CorePrimitive
            {
                Operation: CoreOperation.ListSameItems,
                Arguments: [var first, var second, CoreFunctionValue { Captures: null } hash, CoreFunctionValue { Captures: null } equal],
            }:
                calls.Add(hash.Function);
                calls.Add(equal.Function);
                waiting.Push(first);
                waiting.Push(second);
                return false;
            case CorePrimitive
            {
                Operation: CoreOperation.TaskStart,
                Arguments: [CoreFunctionValue task],
            }:
                calls.Add(task.Function);
                if (task.Captures is { } captures)
                {
                    waiting.Push(captures);
                }

                return false;
            case CorePrimitive primitive:
                PushAll(waiting, primitive.Arguments);
                return false;
            case CoreChoose choose:
                waiting.Push(choose.Condition);
                waiting.Push(choose.WhenTrue);
                waiting.Push(choose.WhenFalse);
                return false;
            case CoreAwait awaited:
                waiting.Push(awaited.Call);
                return false;
            case CoreConstruct made:
                PushAll(waiting, made.Fields);
                return false;
            case CoreIsCase test:
                waiting.Push(test.Value);
                return false;
            case CoreGetField read:
                waiting.Push(read.Value);
                return false;
            case CoreConstant or CoreRead or CoreRef:
                return false;
            default:
                return true;
        }
    }
}
