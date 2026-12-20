using System.Globalization;

namespace Agni.Cli;

public static class SpecScore
{
    public const string Strong = "strong";

    public const string Fair = "fair";

    public const string Weak = "weak";

    public const string NoneTried = "no wrong version was tried";

    public static string? Word(int caught, int tried)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(caught);
        ArgumentOutOfRangeException.ThrowIfNegative(tried);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caught, tried);
        if (tried == 0)
        {
            return null;
        }

        if (caught == tried)
        {
            return Strong;
        }

        return caught * 2 >= tried ? Fair : Weak;
    }

    public static string Text(int caught, int tried) =>
        Word(caught, tried) is { } word
            ? string.Create(CultureInfo.InvariantCulture, $"caught {caught} of {tried} wrong {(tried == 1 ? "version" : "versions")}: {word}")
            : NoneTried;
}
