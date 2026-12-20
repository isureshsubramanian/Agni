using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Loops;

internal static class LoopKit
{
    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F21-loops", "Samples", "loops-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static VerificationReport Verify(string source, CancellationToken cancellationToken) =>
        Verifier.Verify(CoreKit.Lower(source, "f21.agni"), cancellationToken);

    public static LoopVerdict Loop(VerificationReport report, string function, string text)
    {
        LoopVerdict? found = report.Loops.FirstOrDefault(l =>
            string.Equals(l.Function, function, StringComparison.Ordinal) && string.Equals(l.Promise.Text, text, StringComparison.Ordinal));
        return found ?? throw new CheckFailedException(
            $"no loop promise '{text}' in {function}; found: " + string.Join("; ", report.Loops.Select(l => l.Function + ": " + l.Promise.Text)));
    }

    public static void LoopProved(VerificationReport report, string function, string text)
    {
        LoopVerdict verdict = Loop(report, function, text);
        Check.True(verdict.Proved, $"'{text}' in {function} is Proved, but it is not sure: {verdict.Reason}");
    }

    public static void LoopFails(VerificationReport report, string function, string text, LoopFailure failure, string reason)
    {
        LoopVerdict verdict = Loop(report, function, text);
        Check.True(!verdict.Proved, $"'{text}' in {function} is not sure");
        Check.Equal(failure, verdict.Failure, "which part failed");
        Check.Contains(reason, verdict.Reason);
    }

    public static void EverythingProved(VerificationReport report)
    {
        foreach (PromiseVerdict promise in report.Promises)
        {
            Check.True(promise.Proved, $"'{promise.Promise.Text}' of {promise.Function} is Proved, but: {promise.Reason}");
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Check.True(loop.Proved, $"'{loop.Promise.Text}' in {loop.Function} is Proved, but: {loop.Reason}");
        }
    }

    public static CoreProgram Lower(string source) => CoreKit.Lower(source, "f21.agni");
}
