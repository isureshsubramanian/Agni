using System.Security.Cryptography;

namespace Agni.Runtime;

internal static class KeyHash<T>
    where T : notnull
{
    public static IEqualityComparer<T>? Comparer { get; } = typeof(T) == typeof(long) ? (IEqualityComparer<T>)(object)new WholeNumberComparer() : null;

    public static int Of(T key)
    {
        if (key is long whole)
        {
            return WholeNumberHash.Of(whole);
        }

        int hash = EqualityComparer<T>.Default.GetHashCode(key);
        return typeof(T).IsValueType ? WholeNumberHash.Of(hash) : hash;
    }

    private sealed class WholeNumberComparer : IEqualityComparer<long>
    {
        public bool Equals(long x, long y) => x == y;

        public int GetHashCode(long obj) => WholeNumberHash.Of(obj);
    }
}

internal static class WholeNumberHash
{
    private static readonly ulong s_low = Secret();
    private static readonly ulong s_high = Secret();
    private static readonly ulong s_addedLow = Secret();
    private static readonly ulong s_addedHigh = Secret();

    public static int Of(long number)
    {
        ulong key = unchecked((ulong)number);
        ulong upper = Math.BigMul(s_low, key, out ulong lower);
        ulong sum = unchecked(lower + s_addedLow);
        ulong carry = sum < lower ? 1UL : 0UL;
        return unchecked((int)((upper + (s_high * key) + s_addedHigh + carry) >> 32));
    }

    private static ulong Secret() => BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(sizeof(ulong)));
}
