namespace Agni.Prover;

public static class ProofOrder
{
    public static IReadOnlyList<int> ExtraSeeds { get; } = [1, 2, 3];

    public static IReadOnlyList<int> DefaultSeeds { get; } = [0, 1, 2, 3];

    public static List<int> Indices(int count, int orderSeed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var items = new List<int>(count);
        for (int i = 0; i < count; i++)
        {
            items.Add(i);
        }

        return orderSeed == 0 || count < 2 ? items : Permute(items, orderSeed);
    }

    public static List<int> Permute(IReadOnlyList<int> items, int orderSeed)
    {
        ArgumentNullException.ThrowIfNull(items);
        int count = items.Count;
        if (orderSeed == 0 || count < 2)
        {
            return [.. items];
        }

        ulong state = unchecked((ulong)orderSeed);
        int[] order = new int[count];
        while (true)
        {
            for (int i = 0; i < count; i++)
            {
                order[i] = i;
            }

            for (int i = count - 1; i > 0; i--)
            {
                state = NextState(state, out ulong bits);
                int j = (int)(bits % (ulong)(i + 1));
                (order[i], order[j]) = (order[j], order[i]);
            }

            if (!IsIdentity(order))
            {
                var permuted = new List<int>(count);
                for (int i = 0; i < count; i++)
                {
                    permuted.Add(items[order[i]]);
                }

                return permuted;
            }
        }
    }

    private static ulong NextState(ulong state, out ulong bits)
    {
        state = unchecked(state + 0x9E3779B97F4A7C15UL);
        ulong z = state;
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        bits = z ^ (z >> 31);
        return state;
    }

    private static bool IsIdentity(int[] order)
    {
        for (int i = 0; i < order.Length; i++)
        {
            if (order[i] != i)
            {
                return false;
            }
        }

        return true;
    }
}
