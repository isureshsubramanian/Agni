namespace Agni.Web.Access;

internal sealed record PuzzleLevels(int Parts, int EasiestBits, int HardestBits)
{
    internal static PuzzleLevels Product { get; } = new(16, 15, 17);

    internal int BitsFor(int tries)
    {
        int bits = EasiestBits;
        for (long next = SharedGuesses.PuzzleFrom * 4L; bits < HardestBits && tries >= next; next *= 4)
            bits++;

        return bits;
    }
}
