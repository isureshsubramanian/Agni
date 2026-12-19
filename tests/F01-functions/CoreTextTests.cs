using Agni.Core;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreTextTests
{
    [Test]
    private static Task Decimals_use_the_shortest_round_trip_form_with_a_point(CancellationToken cancellationToken)
    {
        (double Value, string Text)[] cases =
        [
            (3.0, "3.0"),
            (0.1, "0.1"),
            (1.5e20, "1.5e20"),
            (1e17, "1.0e17"),
            (1e16, "10000000000000000.0"),
            (1.5e-5, "1.5e-5"),
            (-1.5e300, "-1.5e300"),
            (1e15, "1000000000000000.0"),
            (123456789012345680.0, "1.2345678901234568e17"),
            (0.0001, "0.0001"),
            (0.00001, "1.0e-5"),
            (-2.5, "-2.5"),
            (0.0, "0.0"),
            (-0.0, "-0.0"),
            (123.456, "123.456"),
            (1.7976931348623157e308, "1.7976931348623157e308"),
            (5e-324, "5.0e-324"),
            (double.NaN, "NaN"),
            (double.PositiveInfinity, "Infinity"),
            (double.NegativeInfinity, "-Infinity"),
        ];
        foreach ((double value, string text) in cases)
        {
            Check.Equal(text, CoreText.OfFloat(value), $"text of {value:R}");
            if (double.IsFinite(value))
            {
                Check.Equal(value, double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), $"{text} reads back");
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Whole_numbers_bools_and_bytes_use_invariant_text(CancellationToken cancellationToken)
    {
        Check.Equal("-9223372036854775808", CoreText.OfInt(long.MinValue), "smallest Int");
        Check.Equal("1000000", CoreText.Of(1_000_000L, CoreType.IntType), "no group separators");
        Check.Equal("true", CoreText.Of(true, CoreType.Bool), "true");
        Check.Equal("false", CoreText.OfBool(false), "false");
        Check.Equal("255", CoreText.Of((byte)255, CoreType.Byte), "byte");
        return Task.CompletedTask;
    }
}
