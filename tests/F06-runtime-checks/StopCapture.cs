using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class StopCapture
{
    internal static readonly SourceLocation Here = new("pricing.agni", 12, 9);

    public static (string Message, int ExitCode) Stopped(Action action)
    {
        string message = string.Empty;
        int code = -1;
        try
        {
            using IDisposable scope = ProgramStop.Redirected(m => message = m, c => throw new StopSignal(c));
            action();
        }
        catch (StopSignal signal)
        {
            code = signal.Code;
        }

        Check.True(code >= 0, "the action was expected to stop the program but returned");
        return (message, code);
    }

    public static void NotStopped(Action action)
    {
        using IDisposable scope = ProgramStop.Redirected(m => throw new CheckFailedException("unexpected stop: " + m), _ => throw new CheckFailedException("unexpected exit"));
        action();
    }

    private sealed class StopSignal(int code) : Exception
    {
        public int Code { get; } = code;
    }
}
