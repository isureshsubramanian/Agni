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
        return test.Body.Any(s => Statement(s, calls)) || calls.Any(Reaches);
    }

    private (bool Direct, List<string> Calls) Direct(CoreFunction function)
    {
        if (!_direct.TryGetValue(function.Name, out (bool Direct, List<string> Calls) found))
        {
            var calls = new List<string>();
            bool direct = function.EntryChecks.Concat(function.Body).Any(s => Statement(s, calls));
            found = (direct, calls);
            _direct[function.Name] = found;
        }

        return found;
    }

    private bool Statement(CoreStatement statement, List<string> calls) => statement switch
    {
        CoreSet set => Expression(set.Value, calls),
        CoreDo run => Expression(run.Value, calls),
        CoreIf choice => Expression(choice.Condition, calls) | choice.Then.Any(s => Statement(s, calls)) | choice.Else.Any(s => Statement(s, calls)),
        CoreYield item => Expression(item.Value, calls),
        CoreSequenceLoop loop => Expression(loop.Source, calls) | loop.Before.Any(s => Statement(s, calls)) | loop.Body.Any(s => Statement(s, calls)),
        CoreLoop loop => loop.Before.Any(s => Statement(s, calls)) | Expression(loop.Condition, calls) | loop.Body.Any(s => Statement(s, calls)) | loop.Next.Any(s => Statement(s, calls)),
        CoreJump jump => jump.Value is not null && Expression(jump.Value, calls),
        CoreCheck check => Expression(check.Condition, calls),
        CoreProof => false,
        _ => true,
    };

    private bool Expression(CoreExpression expression, List<string> calls)
    {
        switch (expression)
        {
            case CoreForeignCall:
                return true;
            case CoreInterfaceCall dispatch:
                calls.AddRange(_program.InterfaceImplementations.Where(pair =>
                    pair.Key.Interface == dispatch.Interface && pair.Key.Member == dispatch.Member).Select(pair => pair.Value));
                return Expression(dispatch.Target, calls) || dispatch.Arguments.Any(a => Expression(a, calls));
            case CoreCall call:
                calls.Add(call.Function);
                return call.Arguments.Any(a => Expression(a, calls));
            case CorePrimitive
            {
                Operation: CoreOperation.ListSameItems,
                Arguments: [var first, var second, CoreFunctionValue { Captures: null } hash, CoreFunctionValue { Captures: null } equal],
            }:
                calls.Add(hash.Function);
                calls.Add(equal.Function);
                return Expression(first, calls) | Expression(second, calls);
            case CorePrimitive
            {
                Operation: CoreOperation.TaskStart,
                Arguments: [CoreFunctionValue task],
            }:
                calls.Add(task.Function);
                return task.Captures is { } captures && Expression(captures, calls);
            case CorePrimitive primitive:
                return primitive.Arguments.Any(a => Expression(a, calls));
            case CoreChoose choose:
                return Expression(choose.Condition, calls) | Expression(choose.WhenTrue, calls) | Expression(choose.WhenFalse, calls);
            case CoreAwait awaited:
                return Expression(awaited.Call, calls);
            case CoreConstruct made:
                return made.Fields.Any(f => Expression(f, calls));
            case CoreIsCase test:
                return Expression(test.Value, calls);
            case CoreGetField read:
                return Expression(read.Value, calls);
            case CoreConstant or CoreRead or CoreRef:
                return false;
            default:
                return true;
        }
    }
}
