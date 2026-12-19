using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class BehaviourCheckTests
{
    private static readonly SourceLocation Here = StopCapture.Here;

    private static void Expect(Action action, string expectedMessage)
    {
        (string message, int code) = StopCapture.Stopped(action);
        Check.Equal(expectedMessage + "\n", message, "stop message");
        Check.Equal(ProgramStop.ExitCode, code, "exit code");
    }

    [Test(Smoke = true)]
    private static Task D153_messages_have_the_decided_wording(CancellationToken cancellationToken)
    {
        Check.Equal(
            "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at main.agni:4:13\n",
            ProgramStop.Format(StopKind.DecimalDoesNotFit, new SourceLocation("main.agni", 4, 13), CheckedProgram.RoundDetails(1.0e300)),
            "round message (D-153)");
        Check.Equal(
            "Agni stopped the program: assert failed in total > 0 at main.agni:9:5\n",
            ProgramStop.Format(StopKind.AssertFailed, new SourceLocation("main.agni", 9, 5), "total > 0"),
            "assert message (D-153)");
        Check.Equal(4, (int)StopKind.DecimalDoesNotFit, "stop kind numbers stay fixed");
        Check.Equal(5, (int)StopKind.AssertFailed, "stop kind numbers stay fixed");
        Check.Equal(6, (int)StopKind.ShiftOutOfRange, "stop kind numbers stay fixed");
        Check.Equal(7, (int)StopKind.ExitCodeOutOfRange, "stop kind numbers stay fixed");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Round_halves_away_from_zero_and_stops_when_it_does_not_fit(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(3L, CheckedProgram.Round(2.5, Here), "2.5");
            Check.Equal(-3L, CheckedProgram.Round(-2.5, Here), "-2.5");
            Check.Equal(2L, CheckedProgram.Round(2.4999, Here), "2.4999");
            Check.Equal(long.MinValue, CheckedProgram.Round(-9223372036854775808.0, Here), "smallest Int");
        });
        Expect(
            static () => CheckedProgram.Round(1.0e300, Here),
            "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.Round(double.NaN, Here),
            "Agni stopped the program: decimal does not fit in a whole number in (NaN).round() at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.Round(9223372036854775808.0, Here),
            "Agni stopped the program: decimal does not fit in a whole number in (9.223372036854776e18).round() at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.Round(double.NegativeInfinity, Here),
            "Agni stopped the program: decimal does not fit in a whole number in (-Infinity).round() at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Shift_counts_and_exit_codes_check_their_bounds(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("shift counts", Shift_counts_from_0_to_63_work_and_others_stop),
                ("exit codes", Exit_codes_from_0_to_255_pass_and_others_stop),
            ],
            cancellationToken);

    private static Task Shift_counts_from_0_to_63_work_and_others_stop(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(16L, CheckedProgram.ShiftLeft(1, 4, Here), "1 << 4");
            Check.Equal(long.MinValue, CheckedProgram.ShiftLeft(1, 63, Here), "1 << 63");
            Check.Equal(5L, CheckedProgram.ShiftLeft(5, 0, Here), "5 << 0");
            Check.Equal(-4L, CheckedProgram.ShiftRight(-16, 2, Here), "-16 >> 2 keeps the sign");
            Check.Equal(-1L, CheckedProgram.ShiftRight(-1, 63, Here), "-1 >> 63");
        });
        Expect(
            static () => CheckedProgram.ShiftLeft(1, 64, Here),
            "Agni stopped the program: shift count out of range in 1 << 64 at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.ShiftLeft(1, 70, Here),
            "Agni stopped the program: shift count out of range in 1 << 70 at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.ShiftRight(8, -1, Here),
            "Agni stopped the program: shift count out of range in 8 >> -1 at pricing.agni:12:9");
        Expect(
            static () => CheckedProgram.ShiftRight(8, long.MinValue, Here),
            "Agni stopped the program: shift count out of range in 8 >> -9223372036854775808 at pricing.agni:12:9");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Assert_stops_only_when_false(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () => CheckedProgram.Assert(true, "x == 3", Here));
        Expect(
            static () => CheckedProgram.Assert(false, "total > 0", new SourceLocation("main.agni", 9, 5)),
            "Agni stopped the program: assert failed in total > 0 at main.agni:9:5");
        return Task.CompletedTask;
    }

    private static Task Exit_codes_from_0_to_255_pass_and_others_stop(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(0, CheckedProgram.ExitCode(0, "main", Here), "0");
            Check.Equal(255, CheckedProgram.ExitCode(255, "main", Here), "255");
            Check.Equal(3, CheckedProgram.ExitCode(3, "main", Here), "3");
        });
        Expect(
            static () => CheckedProgram.ExitCode(256, "main", new SourceLocation("main.agni", 1, 4)),
            "Agni stopped the program: exit code out of range in main returned 256 at main.agni:1:4");
        Expect(
            static () => CheckedProgram.ExitCode(-1, "main", new SourceLocation("main.agni", 1, 4)),
            "Agni stopped the program: exit code out of range in main returned -1 at main.agni:1:4");
        Expect(
            static () => CheckedProgram.ExitCode(long.MaxValue, "main", new SourceLocation("main.agni", 1, 4)),
            "Agni stopped the program: exit code out of range in main returned 9223372036854775807 at main.agni:1:4");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Decimal_text_follows_D112_and_D154_to_D156(CancellationToken cancellationToken)
    {
        (double Value, string Text)[] cases =
        [
            (3.0, "3.0"),
            (0.1, "0.1"),
            (-0.0, "-0.0"),
            (0.0001, "0.0001"),
            (0.00001, "1.0e-5"),
            (1.5e-5, "1.5e-5"),
            (10000000000000000.0, "10000000000000000.0"),
            (100000000000000000.0, "1.0e17"),
            (1.5e20, "1.5e20"),
            (5.0e-324, "5.0e-324"),
            (double.NaN, "NaN"),
            (double.PositiveInfinity, "Infinity"),
            (double.NegativeInfinity, "-Infinity"),
        ];
        foreach ((double value, string text) in cases)
        {
            Check.Equal(text, AgniText.OfFloat(value), $"text of {value:R}");
        }

        Check.Equal("true", AgniText.OfBool(true), "true (D-156)");
        Check.Equal("false", AgniText.OfBool(false), "false (D-156)");
        Check.Equal("255", AgniText.OfByte(255), "byte");
        Check.Equal("-9223372036854775808", AgniText.OfInt(long.MinValue), "smallest Int");
        return Task.CompletedTask;
    }
}
