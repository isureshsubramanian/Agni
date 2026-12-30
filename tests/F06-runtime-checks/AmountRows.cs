using Agni.Money;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class AmountRows
{
    internal static Task CheckAmounts(CancellationToken cancellationToken)
    {
        (int Places, string Text, long Units, string Display)[] values =
        [
            (0, "1", 1, "1"),
            (2, "-0", 0, "0.00"),
            (2, "-0.01", -1, "-0.01"),
            (2, "5.1", 510, "5.10"),
            (3, "0.007", 7, "0.007"),
            (18, "0.000000000000000001", 1, "0.000000000000000001"),
            (18, "-9.223372036854775808", long.MinValue, "-9.223372036854775808"),
            (2, "92233720368547758.07", long.MaxValue, "92233720368547758.07"),
            (2, "-92233720368547758.08", long.MinValue, "-92233720368547758.08"),
        ];
        foreach (var row in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = Amount.Parse("USD", row.Places, row.Text);
            Check.True(value.Success, row.Text);
            Check.Equal(row.Units, value.Value!.MinorUnits);
            Check.Equal(row.Display, value.Value.ToDecimalString());
            Check.Equal("USD " + row.Display, value.Value.ToString());
            Check.Equal(value.Value, Amount.FromMinorUnits("USD", row.Places, row.Units).Value);
            Check.Equal(value.Value, Amount.Parse("USD", row.Places, row.Display).Value);
        }

        foreach (string? invalid in new string?[] { null, "", "-", ".", ".5", "1.", "+1", " 1", "1\n", "1,25", "1.2.3", "1e2", "١٢", "1\0", new('9', 41) })
        {
            Check.Equal(AmountError.InvalidText, Amount.Parse("USD", 2, invalid).Error);
        }

        foreach (var (code, places) in new[] { ("US", 2), ("usd", 2), ("U1D", 2), ("USD", -1), ("USD", 19) })
        {
            Check.Equal(AmountError.InvalidUnit, Amount.FromMinorUnits(code, places, 0).Error);
        }

        static Amount Units(long n) => Amount.FromMinorUnits("USD", 2, n).Value!;
        (long Value, long Factor, long Denominator, Rounding Mode, long Result)[] ratios =
        [
            (5, 1, 2, Rounding.NearestEven, 2),
            (5, 1, 2, Rounding.NearestAwayFromZero, 3),
            (-5, 1, 2, Rounding.NearestEven, -2),
            (5, 1, -2, Rounding.NearestAwayFromZero, -3),
            (-7, 1, 2, Rounding.NearestEven, -4),
            (1, -1, 2, Rounding.NearestAwayFromZero, -1),
            (-11, 1, 3, Rounding.NearestEven, -4),
            (10, 1, 3, Rounding.NearestAwayFromZero, 3),
            (long.MinValue, long.MaxValue, long.MaxValue, Rounding.Exact, long.MinValue),
            (long.MinValue, long.MinValue, long.MinValue, Rounding.Exact, long.MinValue),
            (long.MaxValue, long.MaxValue, long.MaxValue, Rounding.Exact, long.MaxValue),
        ];
        foreach (var row in ratios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(Units(row.Result), Units(row.Value).Scale(row.Factor, row.Denominator, row.Mode).Value);
        }

        Check.Equal(Units(30), Amount.Parse("USD", 2, "0.10").Value!.Add(Units(20)).Value);
        Check.Equal(Units(-10), Units(10).Subtract(Units(20)).Value);
        (AmountResult Result, AmountError Issue)[] errors =
        [
            (Amount.Parse("USD", 2, "0.001"), AmountError.ExcessPrecision),
            (Amount.Parse("JPY", 0, "1.0"), AmountError.ExcessPrecision),
            (Amount.Parse("USD", 2, "92233720368547758.08"), AmountError.Overflow),
            (Amount.Parse("USD", 2, "-92233720368547758.09"), AmountError.Overflow),
            (Amount.Parse("USD", 18, new string('9', 40)), AmountError.Overflow),
            (Units(1).Add(Amount.FromMinorUnits("EUR", 2, 1).Value!), AmountError.UnitMismatch),
            (Units(1).Subtract(Amount.FromMinorUnits("USD", 3, 1).Value!), AmountError.UnitMismatch),
            (Units(long.MaxValue).Add(Units(1)), AmountError.Overflow),
            (Units(long.MinValue).Subtract(Units(1)), AmountError.Overflow),
            (Units(long.MinValue).Scale(1, -1, Rounding.Exact), AmountError.Overflow),
            (Units(1).Scale(1, 0, Rounding.Exact), AmountError.DivisionByZero),
            (Units(1).Scale(1, 2, Rounding.Exact), AmountError.RoundingRequired),
            (Units(1).Scale(1, 1, (Rounding)100), AmountError.InvalidRounding),
        ];
        foreach (var row in errors)
        {
            Check.Equal(row.Issue, row.Result.Error);
            Check.True(!row.Result.Success && row.Result.Value is null, "an error has no amount");
        }

        return Task.CompletedTask;
    }
}
