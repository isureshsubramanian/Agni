using Agni.Core;

namespace Agni.Fallbacks;

public static partial class GeneratedTests
{
    private const int RepeatInterval = 4;

    private sealed record RepeatTarget(int List, int? Item, int?[][] Plans);

    private static RepeatTarget[] RepeatTargets(CoreProgram program, CoreFunction function, List<int?[]> explicitLengths)
    {
        var targets = new List<RepeatTarget>();
        for (int list = 0; list < function.Parameters.Count; list++)
        {
            CoreType type = function.Parameters[list].Type;
            if (type.Kind != CoreTypeKind.List || !TwinReplay.SupportsEquality(program, type.Arguments[0]))
            {
                continue;
            }

            int at = list;
            int?[][] plans = [.. explicitLengths.Where(plan => plan[at] is >= 2 and <= MostPlannedLength
                && plan.All(static length => length is null or <= MostOrdinaryLength))];
            int before = targets.Count;
            for (int item = 0; item < function.Parameters.Count; item++)
            {
                if (item != list && function.Parameters[item].Type == type.Arguments[0])
                {
                    targets.Add(new RepeatTarget(list, item, plans));
                }
            }

            if (targets.Count == before)
            {
                targets.Add(new RepeatTarget(list, null, plans));
            }
        }

        return [.. targets];
    }

    private static void RepeatItems(Generated[] inputs, RepeatTarget target, int round, int?[] lengths)
    {
        Generated list = inputs[target.List];
        if (list.Parts.Count == 0)
        {
            return;
        }

        int count = lengths[target.List] ?? Math.Max(4, list.Parts.Count);
        if (count < 2)
        {
            return;
        }

        Generated[] items = list.Parts.Count == count ? [.. list.Parts]
            : [.. Enumerable.Range(0, count).Select(i => list.Parts[i % list.Parts.Count])];
        int start = (round % 3) switch
        {
            0 => 0,
            1 => (count - 2) / 2,
            _ => count - 2,
        };
        Generated repeated = target.Item is int fixedSlot && lengths[fixedSlot] is int needed && InputLength(items[start]) != needed
            ? inputs[fixedSlot] : items[start];
        items[start] = repeated;
        items[start + 1] = repeated;
        if (target.Item is not int slot)
        {
            inputs[target.List] = ValueMaker.OfList(list.Type!, items);
            return;
        }

        int matches = 2 - (round + round / 3) % 3;
        Generated wanted = inputs[slot];
        Generated? distinct = matches < 2 && !CoreValues.Equal(wanted.Value, repeated.Value) ? wanted
            : list.Parts.FirstOrDefault(item => !CoreValues.Equal(item.Value, repeated.Value));
        if (distinct is null && repeated.Value is bool flag)
        {
            distinct = ValueMaker.OfBool(!flag);
        }

        Generated? lookup = matches == 2 ? repeated : distinct;
        if (lookup is null || lengths[slot] is int length && InputLength(lookup) != length)
        {
            return;
        }

        int single = start == 0 ? Math.Min(2, items.Length - 1) : 0;
        for (int i = 0; i < items.Length; i++)
        {
            if (matches == 1 && i == single)
            {
                items[i] = lookup;
            }
            else if (matches == 2 && i != start && i != start + 1 && distinct is not null
                && CoreValues.Equal(items[i].Value, lookup.Value))
            {
                items[i] = distinct;
            }
            else if (matches < 2 && CoreValues.Equal(items[i].Value, lookup.Value))
            {
                items[i] = repeated;
            }
        }

        inputs[slot] = lookup;
        inputs[target.List] = ValueMaker.OfList(list.Type!, items);
    }
}
