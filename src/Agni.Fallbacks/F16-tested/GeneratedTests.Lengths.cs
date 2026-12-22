using Agni.Core;

namespace Agni.Fallbacks;

public static partial class GeneratedTests
{
    private const int MostExplicitLength = 4096;
    private const int MostGeneratedTextLength = 1_000_000;

    private static List<int?[]> ExplicitLengths(CoreProgram program, CoreFunction function, CorePromise[] requires, out int? exceededLimit)
    {
        var sizes = function.Parameters.Select(static _ => new SortedSet<long>()).ToArray();
        foreach (CorePromise promise in requires)
        {
            if (program.FindFunction(promise.Helper) is not { } helper)
            {
                continue;
            }

            int offset = function.InheritedPromises.Contains(promise) ? 1 : 0;
            foreach (CoreJump jump in helper.Body.OfType<CoreJump>())
            {
                if (jump.Value is { } condition)
                {
                    CollectLengths(condition, helper, offset, sizes);
                }
            }
        }

        int[] caps = [.. function.Parameters.Select(static p => p.Type.Kind == CoreTypeKind.Text
            ? MostGeneratedTextLength : MostExplicitLength)];
        exceededLimit = null;
        for (int i = 0; i < sizes.Length; i++)
        {
            if (sizes[i].Count > 0 && sizes[i].Max > caps[i])
            {
                exceededLimit = caps[i];
                break;
            }
        }

        int?[] first = [.. sizes.Select((lengths, i) => lengths.Count > 0 && lengths.Min <= caps[i] ? (int?)lengths.Min : null)];
        var plans = new List<int?[]>();
        if (first.Any(static length => length is not null))
        {
            plans.Add(first);
        }

        for (int i = 0; i < sizes.Length; i++)
        {
            foreach (long length in sizes[i].Skip(1).TakeWhile(length => length <= caps[i]))
            {
                int?[] plan = [.. first];
                plan[i] = (int)length;
                plans.Add(plan);
            }
        }

        return plans;
    }

    private static void CollectLengths(CoreExpression condition, CoreFunction helper, int offset, SortedSet<long>[] sizes)
    {
        if (condition is CoreChoose choice)
        {
            CollectLengths(choice.Condition, helper, offset, sizes);
            CollectLengths(choice.WhenTrue, helper, offset, sizes);
            CollectLengths(choice.WhenFalse, helper, offset, sizes);
        }
        else if (condition is CorePrimitive { Arguments: [var left, var right] } comparison)
        {
            AddLength(left, right, comparison.Operation, reversed: false, helper, offset, sizes);
            AddLength(right, left, comparison.Operation, reversed: true, helper, offset, sizes);
        }
    }

    private static void AddLength(CoreExpression length, CoreExpression bound, CoreOperation comparison, bool reversed,
        CoreFunction helper, int offset, SortedSet<long>[] sizes)
    {
        if (length is not CorePrimitive
            {
                Operation: CoreOperation.ListLength or CoreOperation.SetLength or CoreOperation.MapLength or CoreOperation.TextLength,
                Arguments: [CoreRead read],
            }
            || bound is not CoreConstant { Value: long limit }
            || comparison is not (CoreOperation.Equal or CoreOperation.LessEqual or CoreOperation.GreaterEqual
                or CoreOperation.Less or CoreOperation.Greater))
        {
            return;
        }

        int slot = offset;
        foreach (CoreLocal parameter in helper.Parameters)
        {
            if (parameter.Index == read.Local.Index && slot < sizes.Length)
            {
                if (comparison == (reversed ? CoreOperation.Greater : CoreOperation.Less) && limit > long.MinValue)
                {
                    limit--;
                }
                else if (comparison == (reversed ? CoreOperation.Less : CoreOperation.Greater) && limit < long.MaxValue)
                {
                    limit++;
                }

                bool largeTextUpperBound = length is CorePrimitive { Operation: CoreOperation.TextLength }
                    && limit > MostExplicitLength
                    && (reversed ? comparison is CoreOperation.Greater or CoreOperation.GreaterEqual
                        : comparison is CoreOperation.Less or CoreOperation.LessEqual);
                if (limit >= 0 && !largeTextUpperBound)
                {
                    sizes[slot].Add(limit);
                }

                return;
            }

            slot++;
        }
    }

    private static long InputLength(Generated input) => input.Type?.Kind switch
    {
        CoreTypeKind.Text when input.Value is string text => Agni.Runtime.AgniText.Length(text),
        CoreTypeKind.Map => CoreValues.MapEntries(input.Value)?.Count ?? -1,
        CoreTypeKind.Set => CoreValues.SetItems(input.Value)?.Count ?? -1,
        CoreTypeKind.List => input.Parts.Count,
        _ => -1,
    };
}
