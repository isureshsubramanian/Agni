namespace Agni.Fallbacks;

internal sealed class SplitMix(ulong seed)
{
    private ulong _state = seed;

    public ulong NextBits()
    {
        _state = unchecked(_state + 0x9E3779B97F4A7C15UL);
        ulong z = _state;
        z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
        z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
        return z ^ (z >> 31);
    }

    public int Below(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);
        return (int)(NextBits() % (ulong)bound);
    }

    public long Between(long low, long high)
    {
        ulong span = unchecked((ulong)(high - low)) + 1UL;
        return span == 0 ? unchecked((long)NextBits()) : unchecked(low + (long)(NextBits() % span));
    }

    public double Fraction() => (NextBits() >> 11) * (1.0 / (1UL << 53));

    public bool OneIn(int chances) => Below(chances) == 0;
}
