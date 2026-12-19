using Agni.Core;

namespace Agni.Fallbacks;

internal sealed class ForeignReach
{
    private readonly Dictionary<string, CoreFunction> _functions;
    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

    public ForeignReach(CoreProgram program)
    {
        _functions = program.Functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
    }

    public bool Reaches(string name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Reaches(name, seen);
    }

    private bool Reaches(string name, HashSet<string> seen)
    {
        if (_known.TryGetValue(name, out bool known))
        {
            return known;
        }

        if (!seen.Add(name) || !_functions.TryGetValue(name, out CoreFunction? function))
        {
            return false;
        }

        var calls = new List<string>();
        bool direct = function.Body.Any(s => Statement(s, calls));
        bool reaches = direct || calls.Any(c => Reaches(c, seen));
        _known[name] = reaches;
        return reaches;
    }

    private static bool Statement(CoreStatement statement, List<string> calls) => statement switch
    {
        CoreSet set => Expression(set.Value, calls),
        CoreDo run => Expression(run.Value, calls),
        CoreIf choice => Expression(choice.Condition, calls) | choice.Then.Any(s => Statement(s, calls)) | choice.Else.Any(s => Statement(s, calls)),
        CoreLoop loop => loop.Before.Any(s => Statement(s, calls)) | Expression(loop.Condition, calls) | loop.Body.Any(s => Statement(s, calls)) | loop.Next.Any(s => Statement(s, calls)),
        CoreJump jump => jump.Value is not null && Expression(jump.Value, calls),
        CoreCheck check => Expression(check.Condition, calls),
        _ => true,
    };

    private static bool Expression(CoreExpression expression, List<string> calls)
    {
        switch (expression)
        {
            case CoreForeignCall:
                return true;
            case CoreCall call:
                calls.Add(call.Function);
                return call.Arguments.Any(a => Expression(a, calls));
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
