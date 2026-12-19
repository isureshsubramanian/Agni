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
    private static Task Correct_results_pass_through_unchanged(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(42L, CheckedInt.Add(40, 2, Here), "add");
            Check.Equal(long.MaxValue, CheckedInt.Add(long.MaxValue - 1, 1, Here), "add to max");
            Check.Equal(long.MinValue, CheckedInt.Add(long.MinValue + 1, -1, Here), "add to min");
            Check.Equal(-1L, CheckedInt.Add(long.MinValue, long.MaxValue, Here), "add min and max");
            Check.Equal(long.MinValue, CheckedInt.Subtract(-1, long.MaxValue, Here), "subtract to min");
            Check.Equal(long.MaxValue, CheckedInt.Subtract(0, long.MinValue + 1, Here), "subtract to max");
            Check.Equal(0L, CheckedInt.Subtract(long.MinValue, long.MinValue, Here), "subtract equal");
            Check.Equal(long.MinValue, CheckedInt.Multiply(long.MinValue, 1, Here), "multiply min by 1");
            Check.Equal(long.MaxValue, CheckedInt.Multiply(long.MaxValue, 1, Here), "multiply max by 1");
            Check.Equal(0L, CheckedInt.Multiply(long.MinValue, 0, Here), "multiply min by 0");
            Check.Equal(long.MaxValue, CheckedInt.Multiply(-long.MaxValue, -1, Here), "multiply negatives");
            Check.Equal(-6L, CheckedInt.Multiply(2, -3, Here), "multiply");
        });
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Add_overflow_stops_with_the_documented_message(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedInt.Add(long.MaxValue, 1, Here),
            "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Add(long.MinValue, -1, Here),
            "Agni stopped the program: whole-number overflow in -9223372036854775808 + -1 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Subtract_overflow_stops_at_both_ends(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedInt.Subtract(long.MinValue, 1, Here),
            "Agni stopped the program: whole-number overflow in -9223372036854775808 - 1 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Subtract(0, long.MinValue, Here),
            "Agni stopped the program: whole-number overflow in 0 - -9223372036854775808 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Subtract(long.MaxValue, -1, Here),
            "Agni stopped the program: whole-number overflow in 9223372036854775807 - -1 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Multiply_overflow_stops_at_both_ends(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedInt.Multiply(long.MaxValue, 2, Here),
            "Agni stopped the program: whole-number overflow in 9223372036854775807 * 2 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Multiply(long.MinValue, -1, Here),
            "Agni stopped the program: whole-number overflow in -9223372036854775808 * -1 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Multiply(4_294_967_296, 2_147_483_648, Here),
            "Agni stopped the program: whole-number overflow in 4294967296 * 2147483648 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Divide_and_remainder_give_correct_results(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(-3L, CheckedInt.Divide(-7, 2, Here), "divide rounds toward zero");
            Check.Equal(-1L, CheckedInt.Remainder(-7, 2, Here), "remainder follows the left side");
            Check.Equal(long.MaxValue, CheckedInt.Divide(long.MinValue + 1, -1, Here), "divide by -1");
            Check.Equal(0L, CheckedInt.Remainder(long.MaxValue, -1, Here), "max remainder -1");
            Check.Equal(long.MinValue, CheckedInt.Divide(long.MinValue, 1, Here), "min divided by 1");
            Check.Equal(0L, CheckedInt.Divide(0, long.MinValue, Here), "zero divided");
        });
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Division_by_zero_stops_with_the_documented_message(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedInt.Divide(10, 0, Here),
            "Agni stopped the program: division by zero in 10 / 0 at pricing.agni:12:9");
        Expect(static () => CheckedInt.Remainder(long.MinValue, 0, Here),
            "Agni stopped the program: division by zero in -9223372036854775808 % 0 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Min_value_divided_by_minus_one_is_an_overflow(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedInt.Divide(long.MinValue, -1, Here),
            "Agni stopped the program: whole-number overflow in -9223372036854775808 / -1 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Min_value_remainder_by_minus_one_is_zero(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(0L, CheckedInt.Remainder(long.MinValue, -1, Here), "D-211: the remainder fits, so it is 0");
            Check.Equal(0L, CheckedInt.Remainder(-5, -1, Here), "any remainder by -1 is 0");
        });
        return Task.CompletedTask;
    }

    [Test]
    private static Task Negate_works_and_stops_on_min_value(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(-5L, CheckedInt.Negate(5, Here), "negate");
            Check.Equal(0L, CheckedInt.Negate(0, Here), "negate zero");
            Check.Equal(long.MinValue + 1, CheckedInt.Negate(long.MaxValue, Here), "negate max");
            Check.Equal(long.MaxValue, CheckedInt.Negate(long.MinValue + 1, Here), "negate min+1");
        });
        Expect(static () => CheckedInt.Negate(long.MinValue, Here),
            "Agni stopped the program: whole-number overflow in -(-9223372036854775808) at pricing.agni:12:9");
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
