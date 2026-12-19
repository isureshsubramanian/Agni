using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;

namespace Agni.Tests.NamedProperties;

internal static class PropertyKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F42-named-properties", "Samples", "properties-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static VerificationReport Verify(string source, CancellationToken cancellationToken) =>
        Verifier.Verify(CoreKit.Lower(source, "f42.agni"), cancellationToken);

    public static Task<VerificationReport> ReplayAsync(string source, CancellationToken cancellationToken) =>
        Counterexamples.VerifyAsync(CoreKit.Lower(source, "f42.agni"), runMain: false, cancellationToken);

    public static void IsProved(VerificationReport report, string function, string text) =>
        ProvedKit.IsProved(report, function, text);

    public static void NotProved(VerificationReport report, string function, string text)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(!verdict.Proved, $"'{text}' in {function} is not Proved");
    }

    public static void IsBroken(VerificationReport report, string function, string text)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(verdict.IsBroken, $"'{text}' of {function} is Broken, but it is {(verdict.Proved ? "Proved" : "not sure: " + verdict.Reason)}");
        Check.Contains("broke its promise " + text, verdict.Counterexample!.Stop);
    }

    public static void EverythingProved(VerificationReport report)
    {
        foreach (PromiseVerdict promise in report.Promises)
        {
            Check.True(promise.Proved, $"'{promise.Promise.Text}' in {promise.Function} is Proved, but: {promise.Reason}");
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Check.True(loop.Proved, $"'{loop.Promise.Text}' in {loop.Function} is Proved, but: {loop.Reason}");
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Check.True(overflow.Proved, $"an arithmetic check in {overflow.Function} is Proved, but: {overflow.Reason}");
        }

        ProvedKit.EveryProofPassesTheKernel(report);
    }
}
