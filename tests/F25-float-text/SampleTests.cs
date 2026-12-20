using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.FloatText;

internal static class SampleTests
{
    internal static Task<string> SampleAsync(string sample, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F25-float-text", "Samples", sample + ".agni"), cancellationToken);

    [Test]
    private static Task Decimal_samples_are_proved(CancellationToken cancellationToken) =>
        ProvedSamplesAsync(
        [
            ("f1", "clamp", "ensures result >= lo and result <= hi"),
            ("f2", "abs_value", "ensures result >= 0.0"),
            ("f3", "circle_area", "ensures result >= 0.0"),
            ("f4", "ratio", "ensures result >= 0.0 and result <= 1.0"),
            ("f5", "area", "ensures result >= 0.0 and result <= 1.0e12"),
            ("f6", "later", "ensures result <= b + 0.5"),
            ("f7", "midpoint", "ensures result >= a and result <= b"),
            ("f8", "whole_again", "ensures result == n"),
            ("f9", "cap", "ensures result <= 1.0e308"),
            ("f10", "third", "ensures result > 0.33 and result < 0.34"),
            ("f11", "smallest", "ensures forall x in xs: result <= x"),
        ], cancellationToken);

    [Test]
    private static Task Text_samples_are_proved(CancellationToken cancellationToken) =>
        ProvedSamplesAsync(
        [
            ("t1", "join", "ensures result.length == a.length + b.length"),
            ("t2", "greet", """ensures result.starts_with("Hello, ") and result.length == name.length + 7"""),
            ("t3", "first_part", "ensures result.length == n and t.starts_with(result)"),
            ("t4", "rejoin", "ensures result == t"),
            ("t5", "with_suffix", """ensures result.ends_with(".txt") and result.length == t.length + 4"""),
            ("t6", "bracket", "ensures result.contains(t)"),
            ("t7", "same_order", "ensures result == 0"),
            ("t8", "first_word", "ensures forall w in ws: compare_text(result, w) <= 0"),
            ("t9", "smile", "ensures result == 1"),
            ("t10", "initial", "ensures result.length == 1 and name.starts_with(result)"),
        ], cancellationToken);

    private static async Task ProvedSamplesAsync(
        (string Sample, string Function, string Promise)[] rows, CancellationToken cancellationToken)
    {
        List<string> failures = [];
        foreach (var (sample, function, promise) in rows)
        {
            string source = await SampleAsync(sample, cancellationToken).ConfigureAwait(false);
            try
            {
                VerificationReport report = ProvedKit.Verify(source, cancellationToken);
                ProvedKit.IsProved(report, function, promise);
                if (function == "whole_again")
                {
                    OverflowVerdict fit = ProvedKit.Overflows(report, function)
                        .Single(check => check.Operation.Operation == CoreOperation.RoundToInt);
                    Check.True(fit.Proved, fit.Reason);
                }

                ProvedKit.EveryProofPassesTheKernel(report);
            }
            catch (CheckFailedException failure)
            {
                failures.Add(sample + " " + failure.Message);
            }
        }

        Check.Equal(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [Test]
    private static async Task Decimal_honest_samples_never_claim_a_proof(CancellationToken cancellationToken)
    {
        string distributiveSource = await SampleAsync("fr2", cancellationToken).ConfigureAwait(false);
        VerificationReport distributive = await CheckAsync(distributiveSource, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(distributive, "dist", "ensures result");
        Check.True(!verdict.Proved, verdict.Reason);
        if (verdict.Counterexample is { } example)
        {
            Check.Contains("dist broke its promise", example.Stop);
        }

        string lemma = await SampleAsync("fr1-lemma", cancellationToken).ConfigureAwait(false);
        NotSure(ProvedKit.Verify(lemma, cancellationToken), "back", "ensures (a + b) - b == a", "");

        string sqrt = await SampleAsync("fr8", cancellationToken).ConfigureAwait(false);
        NotSure(await CheckAsync(sqrt, cancellationToken).ConfigureAwait(false), "root", "ensures result >= 0.0", "");
    }

    [Test]
    private static async Task Text_honest_samples_remain_unproved(CancellationToken cancellationToken)
    {
        string digits = await SampleAsync("tr4", cancellationToken).ConfigureAwait(false);
        NotSure(await CheckAsync(digits, cancellationToken).ConfigureAwait(false), "digits",
            """ensures "{n}".length <= 20""", "");

        string longText = await SampleAsync("tr6", cancellationToken).ConfigureAwait(false);
        VerificationReport report = await CheckAsync(longText, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = report.Promises.Single(promise => promise.Function == "long_text");
        Check.True(!verdict.Proved && !verdict.IsBroken, verdict.Reason);
    }

    [Test]
    private static async Task An_unchecked_text_part_reports_a_broken_range_check(CancellationToken cancellationToken)
    {
        string source = await SampleAsync("tb2", cancellationToken).ConfigureAwait(false);
        VerificationReport report = await CheckAsync(source, cancellationToken).ConfigureAwait(false);
        Check.True(report.Results.Any(result => result.Obligation.Function == "head"
            && !result.Proved && result.Counterexample is { Shown: "t = \"\"" } example
            && example.Stop.Contains("text index out of range", StringComparison.Ordinal)),
            "head should report a broken range check with the empty text");
    }
}
