using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RuleStopTests
{
    [Test]
    private static async Task Square(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = OnlyError("type Square = Int where value * value > 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard", error.Message);
    }

    [Test]
    private static async Task Share(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = OnlyError("type Share = Int where 10 / value > 1\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard", error.Message);
    }

    [Test]
    private static async Task Guard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type Guard = Int where value != 0 and 10 / value > 1\n");
    }

    [Test]
    private static async Task Bound(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type Bound = Int where value >= 0 and value <= 1000 and value * value < 500000\n");
    }

    [Test]
    private static async Task Remainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type Remainder = Int where value % -1 == 0\n");
        Diagnostic error = OnlyError("type Division = Int where value / -1 == 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard", error.Message);
    }

    [Test]
    private static async Task Negate(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = OnlyError("type Negate = Int where -value > 0\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard", error.Message);
    }

    [Test]
    private static async Task NegateGuard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type NegateGuard = Int where value != -9223372036854775808 and -value > 0\n");
    }

    [Test]
    private static async Task Written(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type Written = Int where 2 * 3 > 0\n");
    }

    [Test]
    private static async Task Late(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = OnlyError("type Late = Int where value * value > 0 and value <= 10\n", DiagnosticCodes.RangeRuleMayStop);
        Check.Contains("Add an earlier guard", error.Message);
    }

    [Test]
    private static async Task Float(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("type Ratio = Float where value / 0.0 > 1.0\n");
    }

    [Test]
    private static Task Guarded_conversion_returns_error(CancellationToken cancellationToken) =>
        RunsAsync("rulestop", "type Share = Int where value != 0 and 10 / value > 1\nfn main() {\n    match Share.from(0) {\n        Ok(n) => print(\"unexpected\")\n        Err(problem) => print(\"error\")\n    }\n}\n", "error\n", cancellationToken);
    [Test]
    private static async Task GuardedShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Valid = Int where value >= 0 and value <= 31 and value << value == 0\n");
    }
    [Test]
    private static async Task RightShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value >> value == 0\n", DiagnosticCodes.RangeRuleMayStop);
    }
    [Test]
    private static async Task LeftShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value << value == 0\n", DiagnosticCodes.RangeRuleMayStop);
    }
    [Test]
    private static async Task WrittenShiftZero(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Valid = Int where value << 0 == 0\n");
    }
    [Test]
    private static async Task WrittenShiftMax(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Valid = Int where value >> 63 == 0\n");
    }
    [Test]
    private static async Task NegativeShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value << -1 == 0\n", DiagnosticCodes.ShiftCountOutOfRange);
    }
    [Test]
    private static async Task TooLargeShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value >> 64 == 0\n", DiagnosticCodes.ShiftCountOutOfRange);
    }
    [Test]
    private static async Task LateShiftGuard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value << value == 0 and value >= 0 and value <= 63\n", DiagnosticCodes.RangeRuleMayStop);
    }
    [Test]
    private static async Task WrittenRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Valid = Int where value % 3 == 0\n");
    }
    [Test]
    private static async Task VariableRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where 10 % value == 0\n", DiagnosticCodes.RangeRuleMayStop);
    }
    [Test]
    private static async Task NegativeOneRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("type Valid = Int where value % -1 == 0\n");
    }
    [Test]
    private static async Task NegativeOneDivision(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("type Valid = Int where value / -1 == 0\n", DiagnosticCodes.RangeRuleMayStop);
    }
}
