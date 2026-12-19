using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Lemmas;

internal static class LemmaKit
{
    public const string SlowDouble =
        "fn slow_double(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return slow_double(n - 1) + 2\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F22-lemmas", "Samples", "lemmas-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static VerificationReport Verify(string source, CancellationToken cancellationToken) =>
        Verifier.Verify(CoreKit.Lower(source, "f22.agni"), cancellationToken);

    public static PromiseVerdict Promise(VerificationReport report, string function, string text)
    {
        PromiseVerdict? found = report.Promises.FirstOrDefault(p =>
            string.Equals(p.Function, function, StringComparison.Ordinal) && string.Equals(p.Promise.Text, text, StringComparison.Ordinal));
        return found ?? throw new CheckFailedException(
            $"no promise '{text}' in {function}; found: " + string.Join("; ", report.Promises.Select(p => p.Function + ": " + p.Promise.Text)));
    }

    public static void IsProved(VerificationReport report, string function, string text)
    {
        PromiseVerdict verdict = Promise(report, function, text);
        Check.True(verdict.Proved, $"'{text}' in {function} is Proved, but it is not sure: {verdict.Reason}");
    }

    public static void NotSure(VerificationReport report, string function, string text, string reason)
    {
        PromiseVerdict verdict = Promise(report, function, text);
        Check.True(!verdict.Proved, $"'{text}' in {function} is not sure");
        Check.Contains(reason, verdict.Reason);
    }

    public static LoopVerdict Decreases(VerificationReport report, string function)
    {
        LoopVerdict? found = report.Loops.FirstOrDefault(l => string.Equals(l.Function, function, StringComparison.Ordinal) && !l.Promise.IsInvariant);
        return found ?? throw new CheckFailedException($"no decreases line in {function}");
    }

    public static ProofStepVerdict Step(VerificationReport report, string function, string text)
    {
        ProofStepVerdict? found = report.ProofSteps.FirstOrDefault(s =>
            string.Equals(s.Function, function, StringComparison.Ordinal) && s.Text.Contains(text, StringComparison.Ordinal));
        return found ?? throw new CheckFailedException(
            $"no proof step '{text}' in {function}; found: " + string.Join("; ", report.ProofSteps.Select(s => s.Function + ": " + s.Text)));
    }
}
