using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class CheckedIntTests
{
    private static readonly SourceLocation Here = StopCapture.Here;

    private static void Expect(Action action, string expectedMessage)
    {
        (string message, int code) = StopCapture.Stopped(action);
        Check.Equal(expectedMessage + "\n", message, "stop message");
        Check.Equal(ProgramStop.ExitCode, code, "exit code");
    }

    [Test(Smoke = true)]
    private static Task Checked_arithmetic_results_and_stops(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("exact amounts preserve units and reject unsafe arithmetic", AmountRows.CheckAmounts),
                ("checked arithmetic returns representable results", Checked_arithmetic_returns_representable_results),
                ("checked arithmetic stops with documented messages", Checked_arithmetic_stops_with_documented_messages),
            ],
            cancellationToken);

    private static Task Checked_arithmetic_returns_representable_results(CancellationToken cancellationToken)
    {
        (string Label, Func<long> Compute, long Expected)[] rows =
        [
            ("add", static () => CheckedInt.Add(40, 2, Here), 42L),
            ("add to max", static () => CheckedInt.Add(long.MaxValue - 1, 1, Here), long.MaxValue),
            ("add to min", static () => CheckedInt.Add(long.MinValue + 1, -1, Here), long.MinValue),
            ("add min and max", static () => CheckedInt.Add(long.MinValue, long.MaxValue, Here), -1L),
            ("subtract to min", static () => CheckedInt.Subtract(-1, long.MaxValue, Here), long.MinValue),
            ("subtract to max", static () => CheckedInt.Subtract(0, long.MinValue + 1, Here), long.MaxValue),
            ("subtract equal", static () => CheckedInt.Subtract(long.MinValue, long.MinValue, Here), 0L),
            ("multiply min by 1", static () => CheckedInt.Multiply(long.MinValue, 1, Here), long.MinValue),
            ("multiply max by 1", static () => CheckedInt.Multiply(long.MaxValue, 1, Here), long.MaxValue),
            ("multiply min by 0", static () => CheckedInt.Multiply(long.MinValue, 0, Here), 0L),
            ("multiply negatives", static () => CheckedInt.Multiply(-long.MaxValue, -1, Here), long.MaxValue),
            ("multiply", static () => CheckedInt.Multiply(2, -3, Here), -6L),
            ("divide rounds toward zero", static () => CheckedInt.Divide(-7, 2, Here), -3L),
            ("remainder follows the left side", static () => CheckedInt.Remainder(-7, 2, Here), -1L),
            ("divide by -1", static () => CheckedInt.Divide(long.MinValue + 1, -1, Here), long.MaxValue),
            ("max remainder -1", static () => CheckedInt.Remainder(long.MaxValue, -1, Here), 0L),
            ("min divided by 1", static () => CheckedInt.Divide(long.MinValue, 1, Here), long.MinValue),
            ("zero divided", static () => CheckedInt.Divide(0, long.MinValue, Here), 0L),
            ("D-211: the remainder fits, so it is 0", static () => CheckedInt.Remainder(long.MinValue, -1, Here), 0L),
            ("any remainder by -1 is 0", static () => CheckedInt.Remainder(-5, -1, Here), 0L),
            ("negate", static () => CheckedInt.Negate(5, Here), -5L),
            ("negate zero", static () => CheckedInt.Negate(0, Here), 0L),
            ("negate max", static () => CheckedInt.Negate(long.MaxValue, Here), long.MinValue + 1),
            ("negate min+1", static () => CheckedInt.Negate(long.MinValue + 1, Here), long.MaxValue),
        ];
        foreach (var row in rows)
        {
            try
            {
                StopCapture.NotStopped(() => Check.Equal(row.Expected, row.Compute()));
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
        return Task.CompletedTask;
    }

    private static Task Checked_arithmetic_stops_with_documented_messages(CancellationToken cancellationToken)
    {
        (string Label, Action Compute, string Message)[] rows =
        [
            ("Add(long.MaxValue, 1)", static () => CheckedInt.Add(long.MaxValue, 1, Here),
                "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at pricing.agni:12:9"),
            ("Add(long.MinValue, -1)", static () => CheckedInt.Add(long.MinValue, -1, Here),
                "Agni stopped the program: whole-number overflow in -9223372036854775808 + -1 at pricing.agni:12:9"),
            ("Subtract(long.MinValue, 1)", static () => CheckedInt.Subtract(long.MinValue, 1, Here),
                "Agni stopped the program: whole-number overflow in -9223372036854775808 - 1 at pricing.agni:12:9"),
            ("Subtract(0, long.MinValue)", static () => CheckedInt.Subtract(0, long.MinValue, Here),
                "Agni stopped the program: whole-number overflow in 0 - -9223372036854775808 at pricing.agni:12:9"),
            ("Subtract(long.MaxValue, -1)", static () => CheckedInt.Subtract(long.MaxValue, -1, Here),
                "Agni stopped the program: whole-number overflow in 9223372036854775807 - -1 at pricing.agni:12:9"),
            ("Multiply(long.MaxValue, 2)", static () => CheckedInt.Multiply(long.MaxValue, 2, Here),
                "Agni stopped the program: whole-number overflow in 9223372036854775807 * 2 at pricing.agni:12:9"),
            ("Multiply(long.MinValue, -1)", static () => CheckedInt.Multiply(long.MinValue, -1, Here),
                "Agni stopped the program: whole-number overflow in -9223372036854775808 * -1 at pricing.agni:12:9"),
            ("Multiply(4_294_967_296, 2_147_483_648)", static () => CheckedInt.Multiply(4_294_967_296, 2_147_483_648, Here),
                "Agni stopped the program: whole-number overflow in 4294967296 * 2147483648 at pricing.agni:12:9"),
            ("Divide(10, 0)", static () => CheckedInt.Divide(10, 0, Here),
                "Agni stopped the program: division by zero in 10 / 0 at pricing.agni:12:9"),
            ("Remainder(long.MinValue, 0)", static () => CheckedInt.Remainder(long.MinValue, 0, Here),
                "Agni stopped the program: division by zero in -9223372036854775808 % 0 at pricing.agni:12:9"),
            ("Divide(long.MinValue, -1)", static () => CheckedInt.Divide(long.MinValue, -1, Here),
                "Agni stopped the program: whole-number overflow in -9223372036854775808 / -1 at pricing.agni:12:9"),
            ("Negate(long.MinValue)", static () => CheckedInt.Negate(long.MinValue, Here),
                "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at pricing.agni:12:9"),
        ];
        foreach (var row in rows)
        {
            try
            {
                Expect(row.Compute, row.Message);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Results_agree_with_checked_dotnet_arithmetic_on_edge_values(CancellationToken cancellationToken)
    {
        long[] edges = [long.MinValue, long.MinValue + 1, -4_294_967_296, -2, -1, 0, 1, 2, 4_294_967_296, long.MaxValue - 1, long.MaxValue];
        StopCapture.NotStopped(() =>
        {
            foreach (long a in edges)
            {
                foreach (long b in edges)
                {
                    if (Try(() => checked(a + b), out long expected))
                    {
                        Check.Equal(expected, CheckedInt.Add(a, b, Here), $"{a} + {b}");
                    }

                    if (Try(() => checked(a - b), out expected))
                    {
                        Check.Equal(expected, CheckedInt.Subtract(a, b, Here), $"{a} - {b}");
                    }

                    if (Try(() => checked(a * b), out expected))
                    {
                        Check.Equal(expected, CheckedInt.Multiply(a, b, Here), $"{a} * {b}");
                    }
                }
            }
        });

        foreach (long a in edges)
        {
            foreach (long b in edges)
            {
                long x = a;
                long y = b;
                if (!Try(() => checked(x + y), out _))
                {
                    StopCapture.Stopped(() => CheckedInt.Add(x, y, Here));
                }

                if (!Try(() => checked(x - y), out _))
                {
                    StopCapture.Stopped(() => CheckedInt.Subtract(x, y, Here));
                }

                if (!Try(() => checked(x * y), out _))
                {
                    StopCapture.Stopped(() => CheckedInt.Multiply(x, y, Here));
                }
            }
        }

        return Task.CompletedTask;
    }

    private static bool Try(Func<long> compute, out long result)
    {
        try
        {
            result = compute();
            return true;
        }
        catch (OverflowException)
        {
            result = 0;
            return false;
        }
    }
}
