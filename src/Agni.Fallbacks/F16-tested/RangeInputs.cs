using Agni.Core;

namespace Agni.Fallbacks;

internal static class RangeInputs
{
    public static Task<bool> MeetsAsync(CoreProgram program, CoreFunction function, object[] values, CoreRunLimits limits, CancellationToken cancellationToken) =>
        MeetsAsync(program, function, values, limits, null, cancellationToken);

    public static async Task<bool> MeetsAsync(CoreProgram program, CoreFunction function, object[] values, CoreRunLimits limits, WrongVersionRun? run, CancellationToken cancellationToken)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (!await ValueMeetsAsync(program, values[i], function.Parameters[i].RangeShape ?? (function.Parameters[i].RangeType is { } name ? new CoreRangeShape(name, []) : null), limits, run, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<bool> ValueMeetsAsync(CoreProgram program, object? value, CoreRangeShape? shape, CoreRunLimits limits, WrongVersionRun? run, CancellationToken cancellationToken)
    {
        string? rangeName = shape?.Range;
        while (rangeName is not null)
        {
            CoreRangeType range = program.RangeTypes.First(r => string.Equals(r.Name, rangeName, StringComparison.Ordinal));
            CoreRunResult result = run is null
                ? await CoreInterpreter.CallAsync(program, range.Helper, [value!], TextWriter.Null, limits, cancellationToken).ConfigureAwait(false)
                : await run(program, range.Helper, [value!], false, cancellationToken).ConfigureAwait(false);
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
                if (!await ValueMeetsAsync(program, data.Fields[i], ValueMaker.ShapeOf(type, made, i, shape), limits, run, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }
        else if ((value as System.Collections.Immutable.ImmutableList<object?> ?? CoreValues.SetItems(value)) is { } items)
        {
            foreach (object? item in items)
            {
                if (!await ValueMeetsAsync(program, item, shape?.Argument(0), limits, run, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        if (CoreValues.MapEntries(value) is { } entries)
        {
            foreach (KeyValuePair<object, object?> entry in entries)
            {
                if (!await ValueMeetsAsync(program, entry.Key, shape?.Argument(0), limits, run, cancellationToken).ConfigureAwait(false)
                    || !await ValueMeetsAsync(program, entry.Value, shape?.Argument(1), limits, run, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
