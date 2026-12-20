using Agni.Fallbacks;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.TestRunner;

namespace Agni.Tests.Bounded;

internal static class BoundedKit
{
    public const string FileName = "f23.agni";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F23-bounded", "Samples", "bounded-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static Task<VerificationReport> VerifyAsync(string source, int bound, CancellationToken cancellationToken) =>
        BoundedChecks.VerifyAsync(CoreKit.Lower(source, FileName), bound, runMain: true, cancellationToken);

    public static Task<VerificationReport> PlainAsync(string source, CancellationToken cancellationToken) =>
        Counterexamples.VerifyAsync(CoreKit.Lower(source, FileName), runMain: true, cancellationToken);

    public static PromiseVerdict IsBounded(VerificationReport report, string function, string text, int bound)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(verdict.IsBounded, $"'{text}' of {function} is Bounded, but it is {Describe(verdict)}");
        Check.Equal(bound, verdict.Bound ?? 0, "the stated bound");
        Check.True(!verdict.Proved && !verdict.IsBroken, "Bounded is neither Proved nor Broken");
        return verdict;
    }

    public static void NotBounded(VerificationReport report, string function, string text)
    {
        PromiseVerdict verdict = ProvedKit.Promise(report, function, text);
        Check.True(!verdict.IsBounded && !verdict.Proved && !verdict.IsBroken, $"'{text}' of {function} stays not sure, but it is {Describe(verdict)}");
    }

    public static string Describe(PromiseVerdict verdict) =>
        verdict.IsBroken ? "Broken with " + verdict.Counterexample!.Shown
        : verdict.Proved ? "Proved"
        : verdict.IsBounded ? "Bounded " + verdict.Bound
        : "not sure: " + verdict.Reason;

    public static AssertVerdict AssertOf(VerificationReport report, string function, string text) =>
        report.Asserts.Single(a => string.Equals(a.Function, function, StringComparison.Ordinal)
            && string.Equals(a.Check.Description, text, StringComparison.Ordinal));

    public static AssertVerdict AssertIsBounded(VerificationReport report, string function, string text, int bound)
    {
        AssertVerdict verdict = AssertOf(report, function, text);
        Check.True(verdict.IsBounded, $"assert '{text}' of {function} is Bounded, but it is {Describe(verdict)}");
        Check.Equal(bound, verdict.Bound ?? 0, "the stated bound");
        Check.True(!verdict.Proved && !verdict.IsBroken, "Bounded is neither Proved nor Broken");
        return verdict;
    }

    public static void AssertIsProved(VerificationReport report, string function, string text)
    {
        AssertVerdict verdict = AssertOf(report, function, text);
        Check.True(
            verdict.Proved && !verdict.IsBounded && !verdict.IsBroken && verdict.Bound is null,
            $"assert '{text}' of {function} is Proved, but it is {Describe(verdict)}");
    }

    public static void AssertNotBounded(VerificationReport report, string function, string text)
    {
        AssertVerdict verdict = AssertOf(report, function, text);
        Check.True(!verdict.IsBounded && !verdict.Proved && !verdict.IsBroken, $"assert '{text}' of {function} stays not sure, but it is {Describe(verdict)}");
    }

    public static string Describe(AssertVerdict verdict) =>
        verdict.IsBroken ? "Broken with " + verdict.Counterexample!.Shown
        : verdict.Proved ? "Proved"
        : verdict.IsBounded ? "Bounded " + verdict.Bound
        : "not sure: " + verdict.Reason;

    public static void EveryBoundedProofPassesTheKernel(BoundedRun run)
    {
        int proved = 0;
        foreach (ObligationResult result in run.Report.Results.Where(static r => r.Proved))
        {
            KernelResult again = ProofKernel.Check(
                result.Obligation.Goal.Text,
                [.. result.Obligation.Assumptions.Select(static a => a.Text)],
                result.Certificate!);
            Check.True(again.IsAccepted, "the kernel accepts the certificate again: " + again.Reason);
            proved++;
        }

        Check.True(proved > 0, "some path within the bound was proved");
    }
}
