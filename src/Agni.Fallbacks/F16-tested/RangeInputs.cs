using System.Collections.Immutable;
using Agni.Core;

namespace Agni.Fallbacks;

internal static class RangeInputs
{
    internal sealed class CollectionBudget(long steps)
    {
        public long Remaining { get; private set; } = steps;

        public bool Exhausted { get; private set; }

        public bool CanCheck()
        {
            Exhausted |= Remaining <= 0;
            return !Exhausted;
        }

        public void Charge(CoreRunResult result)
        {
            Remaining = Math.Max(0, Remaining - result.Steps);
            Exhausted |= result.Outcome == CoreRunOutcome.OutOfSteps;
        }
    }

    public static Task<bool> MeetsAsync(CoreProgram program, CoreFunction function, object[] values, CoreRunLimits limits, WrongVersionRun? run, CancellationToken cancellationToken) =>
        MeetsAsync(program, function, values, limits, run, null, cancellationToken);

    public static async Task<bool> MeetsAsync(CoreProgram program, CoreFunction function, object[] values, CoreRunLimits limits, WrongVersionRun? run, CollectionBudget? budget, CancellationToken cancellationToken)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (!await ValueMeetsAsync(program, values[i], function.Parameters[i].RangeShape ?? (function.Parameters[i].RangeType is { } name ? new CoreRangeShape(name, []) : null), limits, run, budget, false, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<bool> ValueMeetsAsync(CoreProgram program, object? value, CoreRangeShape? shape, CoreRunLimits limits, WrongVersionRun? run, CollectionBudget? budget, bool collectionMember, CancellationToken cancellationToken)
    {
        CollectionBudget? rangeBudget = collectionMember ? budget : null;
        string? rangeName = shape?.Range;
        while (rangeName is not null)
        {
            if (rangeBudget is not null && !rangeBudget.CanCheck())
            {
                return false;
            }

            CoreRangeType range = program.RangeTypes.First(r => string.Equals(r.Name, rangeName, StringComparison.Ordinal));
            CoreRunLimits checkLimits = rangeBudget is null ? limits : limits with { StepBudget = rangeBudget.Remaining };
            CoreRunResult result = run is null
                ? await CoreInterpreter.CallAsync(program, range.Helper, [value!], TextWriter.Null, checkLimits, cancellationToken).ConfigureAwait(false)
                : await run(program, range.Helper, [value!], false, cancellationToken).ConfigureAwait(false);
            rangeBudget?.Charge(result);
            if (result.Outcome != CoreRunOutcome.Finished || result.Value is not true)
            {
                return false;
            }

            rangeName = range.Parent;
        }

        if (value is CoreDataValue data && program.FindDataType(data.Type) is { } type && type.FindCase(data.Case) is { } made)
        {
            for (int i = 0; i < data.Fields.Count; i++)
            {
                if (!await ValueMeetsAsync(program, data.Fields[i], ValueMaker.ShapeOf(type, made, i, shape), limits, run, budget, false, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }
        else if (value is CoreKeeperValue keeper && program.FindDataType(keeper.Type) is { } kept)
        {
            for (int i = 0; i < keeper.Fields.Count; i++)
            {
                if (!await ValueMeetsAsync(program, keeper.Fields[i], ValueMaker.ShapeOf(kept, kept.Cases[0], i, shape), limits, run, budget, false, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }
        else if ((value as ImmutableList<object?> ?? CoreValues.SetItems(value)) is { } items)
        {
            bool isSet = value is not ImmutableList<object?>;
            foreach (object? item in items)
            {
                if (!await ValueMeetsAsync(program, item, shape?.Argument(0), limits, run, budget, isSet, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        if (CoreValues.MapEntries(value) is { } entries)
        {
            foreach (KeyValuePair<object, object?> entry in entries)
            {
                if (!await ValueMeetsAsync(program, entry.Key, shape?.Argument(0), limits, run, budget, true, cancellationToken).ConfigureAwait(false)
                    || !await ValueMeetsAsync(program, entry.Value, shape?.Argument(1), limits, run, budget, false, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
