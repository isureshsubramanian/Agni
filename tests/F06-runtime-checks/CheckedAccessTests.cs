using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class CheckedAccessTests
{
    private static readonly SourceLocation Here = new("lists.agni", 3, 5);

    private static void Expect(Action action, string expectedMessage, string label = "absent value")
    {
        (string message, int code) = StopCapture.Stopped(action);
        Check.Equal(expectedMessage + "\n", message, label + ": stop message");
        Check.Equal(ProgramStop.ExitCode, code, label + ": exit code");
    }

    [Test(Smoke = true)]
    private static Task Checked_list_access_and_unwrapping(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("valid and invalid list indices", List_index_checks_return_valid_positions_and_stop_otherwise),
                ("present", Present_values_unwrap),
                ("absent", Absent_values_stop_with_the_documented_message),
            ],
            cancellationToken);

    private static Task List_index_checks_return_valid_positions_and_stop_otherwise(CancellationToken cancellationToken)
    {
        (string Label, long Index, int Length, int Expected)[] valid =
        [
            ("first", 0, 3, 0),
            ("last", 2, 3, 2),
            ("huge list", int.MaxValue - 1, int.MaxValue, int.MaxValue - 1),
        ];
        foreach (var row in valid)
        {
            StopCapture.NotStopped(() => Check.Equal(row.Expected, CheckedAccess.Index(row.Index, row.Length, Here), row.Label));
        }

        (string Label, long Index, int Length, string Message)[] invalid =
        [
            ("past the end", 10, 3, "Agni stopped the program: list index out of range in a list of 3 items with index 10 at lists.agni:3:5"),
            ("at the end", 3, 3, "Agni stopped the program: list index out of range in a list of 3 items with index 3 at lists.agni:3:5"),
            ("negative", -1, 3, "Agni stopped the program: list index out of range in a list of 3 items with index -1 at lists.agni:3:5"),
            ("empty list", 0, 0, "Agni stopped the program: list index out of range in a list of 0 items with index 0 at lists.agni:3:5"),
            ("smallest integer", long.MinValue, 3, "Agni stopped the program: list index out of range in a list of 3 items with index -9223372036854775808 at lists.agni:3:5"),
            ("large index", 4_294_967_296, 3, "Agni stopped the program: list index out of range in a list of 3 items with index 4294967296 at lists.agni:3:5"),
        ];
        foreach (var row in invalid)
        {
            Expect(() => CheckedAccess.Index(row.Index, row.Length, Here), row.Message, row.Label);
        }

        return Task.CompletedTask;
    }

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

    private static Task Absent_values_stop_with_the_documented_message(CancellationToken cancellationToken)
    {
        const string Expected = "Agni stopped the program: unwrapped an absent value at lists.agni:3:5";
        Expect(static () => CheckedAccess.Unwrap<string>(null, Here), Expected);
        Expect(static () => CheckedAccess.Unwrap<long>(null, Here), Expected);
        Expect(static () => CheckedAccess.FailAbsent(Here), Expected);
        return Task.CompletedTask;
    }

    [Test(Smoke = true)]
    private static Task Runtime_stop_messages_and_redirection(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("stop message formats", Stop_message_formats),
                ("redirect is restored when disposed", Redirect_is_restored_when_disposed),
                ("d153 messages have the decided wording", BehaviourCheckTests.D153_messages_have_the_decided_wording),
                ("deep value hops carry stops and are capped", Deep_value_hops_carry_stops_and_are_capped),
            ],
            cancellationToken);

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
        Check.Equal(
            "Agni stopped the program: a list would grow past 2,147,483,587 items, the largest list Agni can hold at a.agni:1:2\n",
            ProgramStop.Format(StopKind.TooLarge, new SourceLocation("a.agni", 1, 2), SizeLimit.Details("list", "items", SizeLimit.LargestCollection)),
            "size limit");
        Check.Equal(SizeLimit.LargestCollection, SizeLimit.Grown(1 << 30), "growth stops at the largest list");
        Check.Equal(4, SizeLimit.Grown(0), "growth starts at four items");
        Check.Equal("src/pricing.agni:12:9", new SourceLocation("src/pricing.agni", 12, 9).ToString(), "location text");
        Check.Equal(70, ProgramStop.ExitCode, "provisional exit code");
        return Task.CompletedTask;
    }

    private static Task Deep_value_hops_carry_stops_and_are_capped(CancellationToken cancellationToken)
    {
        StopCapture.NotStopped(() => Check.Equal(7L, DeepValues.Run(() => 7L, Here), "a hop gives back its result"));
        StopCapture.NotStopped(() => Check.Equal(42L, DeepValues.Continue((Func<long, long>)(static x => x + 1), [41L], Here), "a hop calls the helper with its arguments"));
        Expect(
            () => DeepValues.Run(static () => Stops(), Here),
            "Agni stopped the program: division by zero in 1 / 0 at lists.agni:3:5",
            "a stop on the hop thread");
        StopCapture.NotStopped(() => Check.Equal(0L, Hop(DeepValues.MostHops), "the most hops allowed"));
        Expect(() => Hop(DeepValues.MostHops + 1), "Agni stopped the program: a value is nested too deeply at lists.agni:3:5", "one hop too many");
        return Task.CompletedTask;
    }

    private static long Stops()
    {
        ProgramStop.Stop(StopKind.DivisionByZero, Here, "1 / 0");
        return 0L;
    }

    private static long Hop(int left) => left == 0 ? 0L : DeepValues.Run(() => Hop(left - 1), Here);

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
