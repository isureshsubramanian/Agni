using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RuleStopTests
{
    [Test]
    private static async Task Rule_expressions_that_may_stop_are_refused(CancellationToken cancellationToken)
    {
        (string Label, string Source, string? AcceptedSource, string? Message)[] cases =
        [
            ("Square", "type Square = Int where value * value > 0\n", null, "Add an earlier guard"),
            ("Share", "type Share = Int where 10 / value > 1\n", null, "Add an earlier guard"),
            ("Remainder", "type Division = Int where value / -1 == 0\n", "type Remainder = Int where value % -1 == 0\n", "Add an earlier guard"),
            ("Negate", "type Negate = Int where -value > 0\n", null, "Add an earlier guard"),
            ("Late", "type Late = Int where value * value > 0 and value <= 10\n", null, "Add an earlier guard"),
            ("RightShift", "type Valid = Int where value >> value == 0\n", null, null),
            ("LeftShift", "type Valid = Int where value << value == 0\n", null, null),
            ("LateShiftGuard", "type Valid = Int where value << value == 0 and value >= 0 and value <= 63\n", null, null),
            ("VariableRemainder", "type Valid = Int where 10 % value == 0\n", null, null),
            ("NegativeOneDivision", "type Valid = Int where value / -1 == 0\n", null, null),
        ];

        foreach (var row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (row.AcceptedSource is not null)
            {
                NoErrors(row.AcceptedSource, row.Label);
            }

            Diagnostic error = OnlyError(row.Source, DiagnosticCodes.RangeRuleMayStop, row.Label);
            if (row.Message is not null)
            {
                Check.True(error.Message.Contains(row.Message, StringComparison.Ordinal), $"{row.Label}: expected '{row.Message}' in {error.Message}");
            }
        }

        (string Label, string Source)[] shifts =
        [
            ("NegativeShift", "type Valid = Int where value << -1 == 0\n"),
            ("TooLargeShift", "type Valid = Int where value >> 64 == 0\n"),
        ];
        foreach ((string label, string source) in shifts)
        {
            OnlyError(source, DiagnosticCodes.ShiftCountOutOfRange, label);
        }
    }

    [Test]
    private static async Task Rule_expressions_that_cannot_stop_are_allowed(CancellationToken cancellationToken)
    {
        (string Label, string Source)[] cases =
        [
            ("Guard", "type Guard = Int where value != 0 and 10 / value > 1\n"),
            ("Bound", "type Bound = Int where value >= 0 and value <= 1000 and value * value < 500000\n"),
            ("NegateGuard", "type NegateGuard = Int where value != -9223372036854775808 and -value > 0\n"),
            ("Written", "type Written = Int where 2 * 3 > 0\n"),
            ("Float", "type Ratio = Float where value / 0.0 > 1.0\n"),
            ("GuardedShift", "type Valid = Int where value >= 0 and value <= 31 and value << value == 0\n"),
            ("WrittenShiftZero", "type Valid = Int where value << 0 == 0\n"),
            ("WrittenShiftMax", "type Valid = Int where value >> 63 == 0\n"),
            ("WrittenRemainder", "type Valid = Int where value % 3 == 0\n"),
            ("NegativeOneRemainder", "type Valid = Int where value % -1 == 0\n"),
        ];

        foreach (var row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            NoErrors(row.Source, row.Label);
        }
    }
}
