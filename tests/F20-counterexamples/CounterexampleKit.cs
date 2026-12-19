using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;

namespace Agni.Tests.Replayed;

internal static class CounterexampleKit
{
    public static Task<VerificationReport> VerifyAsync(string source, CancellationToken cancellationToken) =>
        Counterexamples.VerifyAsync(CoreKit.Lower(source, "f20.agni"), runMain: true, cancellationToken);

    public static Task<VerificationReport> CheckAsync(string source, CancellationToken cancellationToken) =>
        Counterexamples.VerifyAsync(CoreKit.Lower(source, "f20.agni"), runMain: false, cancellationToken);

    public static PromiseVerdict IsBroken(VerificationReport report, string function, string text, string inputs)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(verdict.IsBroken, $"'{text}' of {function} is Broken, but it is {(verdict.Proved ? "Proved" : "not sure: " + verdict.Reason)}");
        Check.Equal(inputs, verdict.Counterexample!.Shown, "the inputs that break it");
        Check.True(!verdict.Proved, "a broken promise is never Proved");
        return verdict;
    }

    public static void NotSure(VerificationReport report, string function, string text, string reason)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(!verdict.IsBroken, $"'{text}' of {function} is not reported as Broken; inputs: {verdict.Counterexample?.Shown}");
        Check.True(!verdict.Proved, $"'{text}' of {function} is not Proved");
        Check.Contains(reason, verdict.Reason);
    }

    public static OverflowVerdict OverflowIsBroken(VerificationReport report, string function, string inputs)
    {
        IReadOnlyList<OverflowVerdict> overflows = ProvedKit.Overflows(report, function);
        Check.Equal(1, overflows.Count, "one arithmetic operation in " + function);
        OverflowVerdict verdict = overflows[0];
        Check.True(verdict.IsBroken, $"the '{CoreOperations.Symbol(verdict.Operation.Operation)}' in {function} is Broken, but: {verdict.Reason}");
        Check.Equal(inputs, verdict.Counterexample!.Shown, "the inputs that overflow");
        Check.Contains("Agni stopped the program: whole-number overflow", verdict.Counterexample.Stop);
        return verdict;
    }

    public static void NoneBroken(VerificationReport report)
    {
        Check.Equal(0, report.Promises.Count(static p => p.IsBroken), "promises reported as Broken");
        Check.Equal(0, report.Overflows.Count(static o => o.IsBroken), "overflow checks reported as Broken");
    }
}
