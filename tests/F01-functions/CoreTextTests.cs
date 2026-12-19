using Agni.Core;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreTextTests
{
    [Test]
    private static Task Core_value_text_and_text_ordering(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("primitive values use invariant text", Primitive_values_use_invariant_text),
                ("text ordering and compare text", CompareTextTests.Text_ordering_and_compare_text),
            ],
            cancellationToken);

    private static Task Primitive_values_use_invariant_text(CancellationToken cancellationToken)
    {
        (string Text, Func<string> Format, double? Float)[] rows =
        [
            ("3.0", static () => CoreText.OfFloat(3.0), 3.0),
            ("0.1", static () => CoreText.OfFloat(0.1), 0.1),
            ("1.5e20", static () => CoreText.OfFloat(1.5e20), 1.5e20),
            ("1.0e17", static () => CoreText.OfFloat(1e17), 1e17),
            ("10000000000000000.0", static () => CoreText.OfFloat(1e16), 1e16),
            ("1.5e-5", static () => CoreText.OfFloat(1.5e-5), 1.5e-5),
            ("-1.5e300", static () => CoreText.OfFloat(-1.5e300), -1.5e300),
            ("1000000000000000.0", static () => CoreText.OfFloat(1e15), 1e15),
            ("1.2345678901234568e17", static () => CoreText.OfFloat(123456789012345680.0), 123456789012345680.0),
            ("0.0001", static () => CoreText.OfFloat(0.0001), 0.0001),
            ("1.0e-5", static () => CoreText.OfFloat(0.00001), 0.00001),
            ("-2.5", static () => CoreText.OfFloat(-2.5), -2.5),
            ("0.0", static () => CoreText.OfFloat(0.0), 0.0),
            ("-0.0", static () => CoreText.OfFloat(-0.0), -0.0),
            ("123.456", static () => CoreText.OfFloat(123.456), 123.456),
            ("1.7976931348623157e308", static () => CoreText.OfFloat(1.7976931348623157e308), 1.7976931348623157e308),
            ("5.0e-324", static () => CoreText.OfFloat(5e-324), 5e-324),
            ("NaN", static () => CoreText.OfFloat(double.NaN), double.NaN),
            ("Infinity", static () => CoreText.OfFloat(double.PositiveInfinity), double.PositiveInfinity),
            ("-Infinity", static () => CoreText.OfFloat(double.NegativeInfinity), double.NegativeInfinity),
            ("-9223372036854775808", static () => CoreText.OfInt(long.MinValue), null),
            ("1000000", static () => CoreText.Of(1_000_000L, CoreType.IntType), null),
            ("true", static () => CoreText.Of(true, CoreType.Bool), null),
            ("false", static () => CoreText.OfBool(false), null),
            ("255", static () => CoreText.Of((byte)255, CoreType.Byte), null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(row.Text, row.Format(), $"formatted text for {row.Text}");
            if (row.Float is double value && double.IsFinite(value))
            {
                Check.Equal(value, double.Parse(row.Text, System.Globalization.CultureInfo.InvariantCulture), $"{row.Text} reads back");
            }
        }

        return Task.CompletedTask;
    }
}
