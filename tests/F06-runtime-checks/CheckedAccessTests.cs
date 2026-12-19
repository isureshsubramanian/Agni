using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class CheckedAccessTests
{
    private static readonly SourceLocation Here = new("lists.agni", 3, 5);

    private static void Expect(Action action, string expectedMessage)
    {
        (string message, int code) = StopCapture.Stopped(action);
        Check.Equal(expectedMessage + "\n", message, "stop message");
        Check.Equal(ProgramStop.ExitCode, code, "exit code");
    }

    [Test]
    private static Task Valid_indexes_are_returned(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal(0, CheckedAccess.Index(0, 3, Here), "first");
            Check.Equal(2, CheckedAccess.Index(2, 3, Here), "last");
            Check.Equal(int.MaxValue - 1, CheckedAccess.Index(int.MaxValue - 1, int.MaxValue, Here), "huge list");
        });
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Index_past_the_end_stops_with_the_documented_message(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedAccess.Index(10, 3, Here),
            "Agni stopped the program: list index out of range in a list of 3 items with index 10 at lists.agni:3:5");
        Expect(static () => CheckedAccess.Index(3, 3, Here),
            "Agni stopped the program: list index out of range in a list of 3 items with index 3 at lists.agni:3:5");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Negative_and_huge_indexes_and_empty_lists_stop(CancellationToken cancellationToken)
    {
        Expect(static () => CheckedAccess.Index(-1, 3, Here),
            "Agni stopped the program: list index out of range in a list of 3 items with index -1 at lists.agni:3:5");
        Expect(static () => CheckedAccess.Index(0, 0, Here),
            "Agni stopped the program: list index out of range in a list of 0 items with index 0 at lists.agni:3:5");
        Expect(static () => CheckedAccess.Index(long.MinValue, 3, Here),
            "Agni stopped the program: list index out of range in a list of 3 items with index -9223372036854775808 at lists.agni:3:5");
        Expect(static () => CheckedAccess.Index(4_294_967_296, 3, Here),
            "Agni stopped the program: list index out of range in a list of 3 items with index 4294967296 at lists.agni:3:5");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Present_values_unwrap(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(static () =>
        {
            Check.Equal("x", CheckedAccess.Unwrap<string>("x", Here), "reference");
            Check.Equal(7L, CheckedAccess.Unwrap<long>(7L, Here), "value type");
            Check.Equal(0L, CheckedAccess.Unwrap<long>(0L, Here), "zero is present");
        });
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Absent_values_stop_with_the_documented_message(CancellationToken cancellationToken)
    {
        const string Expected = "Agni stopped the program: unwrapped an absent value at lists.agni:3:5";
        Expect(static () => CheckedAccess.Unwrap<string>(null, Here), Expected);
        Expect(static () => CheckedAccess.Unwrap<long>(null, Here), Expected);
        Expect(static () => CheckedAccess.FailAbsent(Here), Expected);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Stop_message_formats(CancellationToken cancellationToken)
    {
        Check.Equal(
            "Agni stopped the program: division by zero at a.agni:1:2\n",
            ProgramStop.Format(StopKind.DivisionByZero, new SourceLocation("a.agni", 1, 2), string.Empty),
            "no details");
        Check.Equal(
            "Agni stopped the program: whole-number overflow in 1 + 2 at a.agni:1:2\n",
            ProgramStop.Format(StopKind.Overflow, new SourceLocation("a.agni", 1, 2), "1 + 2"),
            "with details");
        Check.Equal("src/pricing.agni:12:9", new SourceLocation("src/pricing.agni", 12, 9).ToString(), "location text");
        Check.Equal(70, ProgramStop.ExitCode, "provisional exit code");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Redirect_is_restored_when_disposed(CancellationToken cancellationToken)
    {
        string inner = string.Empty;
        using (ProgramStop.Redirected(m => inner = m, static _ => throw new InvalidOperationException("exit")))
        {
            _ = Check_throws(static () => ProgramStop.Stop(StopKind.Overflow, new SourceLocation("a.agni", 1, 1), "x"));
        }

        Check.Contains("whole-number overflow in x", inner);

        string second = string.Empty;
        using (ProgramStop.Redirected(m => second = m, static _ => throw new InvalidOperationException("exit")))
        {
            _ = Check_throws(static () => ProgramStop.Stop(StopKind.AbsentValue, new SourceLocation("b.agni", 2, 2), string.Empty));
        }

        Check.Contains("absent value", second);
        Check.DoesNotContain("absent value", inner);
        return Task.CompletedTask;
    }

    private static bool Check_throws(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return true;
        }

        throw new CheckFailedException("expected the exit action to be called");
    }
}
