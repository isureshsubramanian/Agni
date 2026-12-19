using Agni.Core;
using Agni.Diagnostics;
using Agni.Kernel;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class ProvedKit
{
    internal sealed record PromiseExpectation(string Function, string Text, string? NotSureReason = null);

    internal sealed record ProofCase(
        string Label,
        string Source,
        PromiseExpectation[] Promises,
        string? OverflowFunction = null,
        bool Replay = false);

    public static void CheckProofCases(ProofCase[] cases, CancellationToken cancellationToken)
    {
        foreach (ProofCase row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = Verify(row.Source, cancellationToken);
                foreach (PromiseExpectation promise in row.Promises)
                {
                    if (promise.NotSureReason is string reason)
                    {
                        NotSure(report, promise.Function, promise.Text, reason);
                    }
                    else
                    {
                        IsProved(report, promise.Function, promise.Text);
                    }
                }

                if (row.OverflowFunction is string function)
                {
                    AllOverflowsProved(report, function);
                }

                if (row.Replay)
                {
                    EveryProofPassesTheKernel(report);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F19-proved", "Samples", "proved-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static VerificationReport Verify(string source, CancellationToken cancellationToken) =>
        Verifier.Verify(CoreKit.Lower(source, "f19.agni"), cancellationToken);

    public static PromiseVerdict Promise(VerificationReport report, string function, string text)
    {
        PromiseVerdict? found = report.Promises.FirstOrDefault(p =>
            string.Equals(p.Function, function, StringComparison.Ordinal) && string.Equals(p.Promise.Text, text, StringComparison.Ordinal));
        return found ?? throw new CheckFailedException(
            $"no promise '{text}' on {function}; found: " + string.Join("; ", report.Promises.Select(p => p.Function + ": " + p.Promise.Text)));
    }

    public static void IsProved(VerificationReport report, string function, string text)
    {
        PromiseVerdict verdict = Promise(report, function, text);
        Check.True(verdict.Proved, $"'{text}' of {function} is Proved, but it is not sure: {verdict.Reason}");
    }

    public static void NotSure(VerificationReport report, string function, string text, string reason)
    {
        PromiseVerdict verdict = Promise(report, function, text);
        Check.True(!verdict.Proved, $"'{text}' of {function} is not sure");
        Check.Contains(reason, verdict.Reason);
    }

    public static IReadOnlyList<OverflowVerdict> Overflows(VerificationReport report, string function) =>
        [.. report.Overflows.Where(o => string.Equals(o.Function, function, StringComparison.Ordinal))];

    public static void AllOverflowsProved(VerificationReport report, string function)
    {
        IReadOnlyList<OverflowVerdict> overflows = Overflows(report, function);
        Check.True(overflows.Count > 0, function + " has arithmetic to check");
        foreach (OverflowVerdict overflow in overflows)
        {
            Check.True(overflow.Proved, $"'{CoreOperations.Symbol(overflow.Operation.Operation)}' in {function} cannot overflow, but it is not sure: {overflow.Reason}");
        }
    }

    public static void EveryProofPassesTheKernel(VerificationReport report)
    {
        foreach (ObligationResult result in report.Results.Where(static r => r.Proved))
        {
            KernelResult again = ProofKernel.Check(
                result.Obligation.Goal.Text,
                [.. result.Obligation.Assumptions.Select(static a => a.Text)],
                result.Certificate!);
            Check.True(again.IsAccepted, "the kernel accepts the certificate again: " + again.Reason);
        }
    }

    public static string Position(string source, string marker)
    {
        int at = source.IndexOf(marker, StringComparison.Ordinal);
        Check.True(at >= 0, "the source contains " + marker);
        var file = new SourceFile("f19.agni", source);
        LinePosition position = file.GetPosition(at);
        return "line " + position.Line + ", column " + position.Column;
    }
}
