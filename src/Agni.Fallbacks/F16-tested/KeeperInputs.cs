using System.Collections.Immutable;
using Agni.Core;

namespace Agni.Fallbacks;

internal static class KeeperInputs
{
    private const int Deepest = 64;

    public static bool HasKeeper(object? value, int depth = 0) => depth <= Deepest && value switch
    {
        CoreKeeperValue => true,
        CoreDataValue data => data.Fields.Any(f => HasKeeper(f, depth + 1)),
        ImmutableList<object?> items => items.Any(i => HasKeeper(i, depth + 1)),
        _ => CoreValues.MapEntries(value) is { } entries && entries.Any(e => HasKeeper(e.Value, depth + 1)),
    };

    public static object? Copy(object? value, int depth = 0)
    {
        if (depth > Deepest || !HasKeeper(value, depth))
        {
            return value;
        }

        return value switch
        {
            CoreKeeperValue keeper => new CoreKeeperValue(keeper.Type, [.. keeper.Fields.Select(f => Copy(f, depth + 1))]),
            CoreDataValue data => new CoreDataValue(data.Type, data.Case, [.. data.Fields.Select(f => Copy(f, depth + 1))]),
            ImmutableList<object?> items => ImmutableList.CreateRange(items.Select(i => Copy(i, depth + 1))),
            _ when CoreValues.MapEntries(value) is { } entries =>
                CoreValues.MapOf([.. entries.Select(e => new KeyValuePair<object, object?>(e.Key, Copy(e.Value, depth + 1)))]),
            _ => value,
        };
    }

    public static object[] CopyAll(object[] values) => [.. values.Select(static v => Copy(v)!)];

    public static async Task<bool> MeetAsync(CoreProgram program, object[] values, CoreRunLimits limits, CancellationToken cancellationToken)
    {
        foreach (object value in values)
        {
            if (await BrokenAsync(program, value, limits, 0, cancellationToken).ConfigureAwait(false) is not null)
            {
                return false;
            }
        }

        return true;
    }

    public static async Task<string?> BrokenAsync(CoreProgram program, object? value, CoreRunLimits limits, int depth, CancellationToken cancellationToken)
    {
        if (depth > Deepest || !HasKeeper(value, depth))
        {
            return null;
        }

        switch (value)
        {
            case CoreKeeperValue keeper:
            {
                if (program.FindDataType(keeper.Type) is not { IsKeeper: true, KeeperRulesKnown: true } data)
                {
                    return "the keeper " + keeper.Type + " is declared in another file, so its invariant cannot be checked on a value";
                }

                foreach (string helper in data.KeeperInvariants)
                {
                    CoreRunResult kept = await CoreInterpreter.CallAsync(program, helper, [keeper], TextWriter.Null, limits, cancellationToken).ConfigureAwait(false);
                    if (kept.Outcome != CoreRunOutcome.Finished || kept.Value is not true)
                    {
                        return RuleText(program, helper);
                    }
                }

                foreach (object? field in keeper.Fields)
                {
                    if (await BrokenAsync(program, field, limits, depth + 1, cancellationToken).ConfigureAwait(false) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            }

            case CoreDataValue data:
                foreach (object? field in data.Fields)
                {
                    if (await BrokenAsync(program, field, limits, depth + 1, cancellationToken).ConfigureAwait(false) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            case ImmutableList<object?> items:
                foreach (object? item in items)
                {
                    if (await BrokenAsync(program, item, limits, depth + 1, cancellationToken).ConfigureAwait(false) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
            default:
                foreach (KeyValuePair<object, object?> entry in CoreValues.MapEntries(value) ?? [])
                {
                    if (await BrokenAsync(program, entry.Value, limits, depth + 1, cancellationToken).ConfigureAwait(false) is { } inner)
                    {
                        return inner;
                    }
                }

                return null;
        }
    }

    private static string RuleText(CoreProgram program, string helper)
    {
        string keeper = program.ShownName(helper);
        if (program.FindFunction(helper) is { } function && function.Span.End <= program.Source.Text.Length && function.Span.Length > 0)
        {
            string text = string.Join(" ", program.Source.Text[function.Span.Start..function.Span.End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return "'" + text + "' of " + keeper;
        }

        return "an invariant of " + keeper;
    }

    public static bool IsKeeperFunction(CoreProgram program, CoreFunction function) =>
        function.Parameters.Count > 0 && string.Equals(function.Parameters[0].Name, SavedTest.SelfName, StringComparison.Ordinal)
        && program.FindDataType(function.Parameters[0].Type.Name) is { IsKeeper: true };

    public static bool ChangesKeeper(CoreProgram program, CoreFunction function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { function.Name };
        var pending = new Stack<CoreFunction>();
        pending.Push(function);
        string owner = function.Parameters[0].Type.Name;
        while (pending.TryPop(out CoreFunction? next))
        {
            foreach (CoreExpression expression in Expressions(next.Body))
            {
                if (expression is CorePrimitive { Operation: CoreOperation.KeeperSet })
                {
                    return true;
                }

                if (expression is CoreCall call && call.Function.StartsWith(owner + ".", StringComparison.Ordinal)
                    && seen.Add(call.Function) && program.FindFunction(call.Function) is { } inner)
                {
                    pending.Push(inner);
                }
            }
        }

        return false;
    }

    private static IEnumerable<CoreExpression> Expressions(IEnumerable<CoreStatement> statements)
    {
        foreach (CoreStatement statement in statements)
        {
            IEnumerable<CoreExpression> tops = statement switch
            {
                CoreSet set => [set.Value],
                CoreDo effect => [effect.Value],
                CoreIf choice => [choice.Condition, .. Expressions(choice.Then), .. Expressions(choice.Else)],
                CoreLoop loop => [loop.Condition, .. Expressions(loop.Before), .. Expressions(loop.Body), .. Expressions(loop.Next)],
                CoreSequenceLoop loop => [loop.Source, .. Expressions(loop.Before), .. Expressions(loop.Body)],
                CoreJump { Value: { } value } => [value],
                CoreCheck check => [check.Condition],
                _ => [],
            };
            foreach (CoreExpression top in tops)
            {
                foreach (CoreExpression inner in Within(top))
                {
                    yield return inner;
                }
            }
        }
    }

    private static IEnumerable<CoreExpression> Within(CoreExpression expression)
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
            CoreAwait awaited => [awaited.Call],
            CoreDatabaseCall call => [.. new[] { call.Database, call.Values, call.Most }.OfType<CoreExpression>()],
            CoreDatabaseValue value => value.Arguments,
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
}
