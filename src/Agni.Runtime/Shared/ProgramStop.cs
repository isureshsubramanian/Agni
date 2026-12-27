using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

public static class ProgramStop
{
    public const int ExitCode = 70;

    public const string Prefix = "Agni stopped the program: ";

    public const string CallPrefix = "Agni stopped this call: ";

    private static readonly AsyncLocal<Redirect?> s_redirect = new();
    private static int s_stopping;
    private static volatile bool s_ownsProgram;

    internal static bool ClosesProgram => s_ownsProgram || s_redirect.Value is not null;

    internal static void OwnProgram() => s_ownsProgram = true;

    public static string Format(StopKind kind, SourceLocation location, string details)
    {
        if (kind is StopKind.RequiresBroken or StopKind.EnsuresBroken or StopKind.InvariantBroken or StopKind.RangeRuleBroken or StopKind.PromiseBitsLost or StopKind.TooLarge or StopKind.DotNetTooOld)
        {
            return Prefix + details + " at " + location + "\n";
        }

        string phrase = kind switch
        {
            StopKind.Overflow => "whole-number overflow",
            StopKind.DivisionByZero => "division by zero",
            StopKind.IndexOutOfRange => "list index out of range",
            StopKind.TextIndexOutOfRange => "text index out of range",
            StopKind.EmptyTextToFind => "the text to look for is empty",
            StopKind.AbsentValue => "unwrapped an absent value",
            StopKind.DecimalDoesNotFit => "decimal does not fit in a whole number",
            StopKind.AssertFailed => "assert failed",
            StopKind.ShiftOutOfRange => "shift count out of range",
            StopKind.ExitCodeOutOfRange => "exit code out of range",
            StopKind.ForeignFailed => "a .NET method failed",
            StopKind.ForeignGaveAbsent => "a .NET method gave back no value",
            StopKind.ForeignNumberTooBig => "number too big for .NET",
            StopKind.UnwrappedFailure => "unwrapped a failure",
            StopKind.ValueContainsItself => "a value contains itself",
            StopKind.ValueTooDeep => "a value is nested too deeply",
            StopKind.NotText => "a .NET object cannot be turned into text",
            StopKind.CallsTooDeep => "out of stack: calls nested too deep",
            _ => "unknown failure",
        };
        string middle = string.IsNullOrEmpty(details) ? string.Empty : (kind == StopKind.UnwrappedFailure ? ": " + DataText.OneLine(details) : " in " + details);
        return Prefix + phrase + middle + " at " + location + "\n";
    }

    [DoesNotReturn]
    public static void Stop(StopKind kind, SourceLocation location, string details)
    {
        Redirect? redirect = s_redirect.Value;
        if (redirect is not null)
        {
            string redirectedMessage = Format(kind, location, details);
            redirect.Write(redirectedMessage);
            redirect.Exit(ExitCode);
            throw new InvalidOperationException("The exit action returned; a program stop must end the process.");
        }

        if (!s_ownsProgram && !AgniKeeper.VisitsUnguarded)
        {
            string report = Format(kind, location, details);
            StopReport.TryAppend(report);
            throw new AgniStopException(kind, location, string.Concat(CallPrefix, report.AsSpan(Prefix.Length).TrimEnd()));
        }

        if (Interlocked.CompareExchange(ref s_stopping, 1, 0) != 0)
        {
            while (true)
            {
                Thread.Sleep(Timeout.Infinite);
            }
        }

        string message = Format(kind, location, details);
        Console.Error.Write(message);
        Console.Error.Flush();
        if (StopReport.TryAppend(message) is string reportProblem)
        {
            Console.Error.Write(reportProblem);
            Console.Error.Flush();
        }

        Environment.Exit(ExitCode);
    }

    public static IDisposable Redirected(Action<string> write, Action<int> exit)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(exit);
        Redirect? previous = s_redirect.Value;
        s_redirect.Value = new Redirect(write, exit);
        return new Restore(previous);
    }

    private sealed record Redirect(Action<string> Write, Action<int> Exit);

    private sealed class Restore(Redirect? previous) : IDisposable
    {
        public void Dispose() => s_redirect.Value = previous;
    }
}
