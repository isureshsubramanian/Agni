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
                CoreLoop loop => Statements(loop.Before.Concat(loop.Body).Concat(loop.Next)),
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
            CoreExpression? top = statement switch
            {
                CoreSet set => set.Value,
                CoreDo effect => effect.Value,
                CoreIf choice => choice.Condition,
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
        yield return expression;
        IEnumerable<CoreExpression> parts = expression switch
        {
            CorePrimitive primitive => primitive.Arguments,
            CoreCall call => call.Arguments,
            CoreChoose choose => [choose.Condition, choose.WhenTrue, choose.WhenFalse],
            CoreConstruct construct => construct.Fields,
            CoreIsCase isCase => [isCase.Value],
            CoreGetField field => [field.Value],
            CoreForeignCall foreign => foreign.Arguments,
            CoreAwait awaited => [awaited.Call],
            _ => [],
        };
        foreach (CoreExpression part in parts)
        {
            foreach (CoreExpression inner in Within(part))
            {
                yield return inner;
            }
        }
    }

    public static HashSet<int> Changed(CoreLoop loop)
    {
        var changed = new HashSet<int>();
        IReadOnlyList<CoreStatement> all = [.. loop.Before, .. loop.Body, .. loop.Next];
        foreach (CoreStatement statement in Statements(all))
        {
            if (statement is CoreSet set)
            {
                changed.Add(set.Local.Index);
            }
        }

        foreach (CoreExpression expression in Expressions(all))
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

    public ProgramFacts(CoreProgram program)
    {
        this.program = program;
        foreach (CoreFunction function in program.Functions)
        {
            var called = new HashSet<string>(StringComparer.Ordinal);
            bool steady = !function.IsAsync;
            foreach (CoreExpression expression in CoreWalk.Expressions(function.Body))
            {
                switch (expression)
                {
                    case CoreCall call:
                        called.Add(call.Function);
                        break;
                    case CoreForeignCall or CoreAwait:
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

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach ((string name, HashSet<string> called) in calls)
            {
                if (!unsteady.Contains(name) && called.Overlaps(unsteady))
                {
                    unsteady.Add(name);
                    grew = true;
                }
            }
        }
    }

    public bool IsSteady(string function) => !unsteady.Contains(function);

    public bool CallsItself(string function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>(calls.GetValueOrDefault(function) ?? []);
        while (stack.Count > 0)
        {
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

    public CoreFunction? Find(string name) => program.FindFunction(name);

    public bool CallsItselfThroughOthers(string function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>((calls.GetValueOrDefault(function) ?? []).Where(c => !string.Equals(c, function, StringComparison.Ordinal)));
        while (stack.Count > 0)
        {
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

    public bool Calls(string caller, string callee) =>
        calls.TryGetValue(caller, out HashSet<string>? called) && called.Contains(callee);
}
