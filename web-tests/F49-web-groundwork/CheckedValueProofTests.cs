using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class CheckedValueProofTests
{
    [Test]
    private static async Task Promises_about_checked_values_are_proved_only_when_true_and_broken_only_with_real_values(CancellationToken cancellationToken)
    {
        string source = CheckedValuesKit.Sample("values-proofs");
        CoreProgram program = CoreLowering.Lower(Checker.Check(Parser.Parse(new SourceFile("proofs.agni", source))));
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        Check.True(!report.Asserts.Single(static a => a.Function == "steady").Proved, "two readings of the clock are not proved to be equal");
        Check.True(!report.Asserts.Single(static a => a.Function == "steady_settings").Proved, "two readings of a setting are not proved to be equal");
        (string Function, string Verdict)[] rows =
        [
            ("order", "proved"),
            ("move", "proved"),
            ("written", "not sure"),
            ("same_again", "not sure"),
            ("wrong_settings", "not sure"),
            ("wrong_day", "broken"),
            ("wrong_stay", "broken"),
        ];
        foreach ((string function, string verdict) in rows)
        {
            PromiseVerdict[] ensures = [.. report.Promises.Where(p => p.Function == function && p.Promise.Kind == CorePromiseKind.Ensures)];
            string found = ensures.All(static p => p.Proved) ? "proved" : ensures.Any(static p => p.IsBroken) ? "broken" : "not sure";
            Check.Equal(verdict, found, function);
        }

        CounterexampleInput day = Broken(report, "wrong_day").Inputs.Single();
        Check.True(WebValueChecks.Fits(day.Text.Trim('"'), WebValueChecks.Date), "the shown day is a real day: " + day.Text);
        Check.Contains("test_secret(", Broken(report, "wrong_stay").Inputs.Single().Source ?? "no source");
        string body = "    let _ = wrong_stay(" + Broken(report, "wrong_stay").Inputs.Single().Source + ")";
        Check.Equal("", await CheckedValuesKit.ErrorCodes(SavedTest.Append(source, "saved", body), cancellationToken).ConfigureAwait(false), body);
    }

    private static Counterexample Broken(VerificationReport report, string function) =>
        report.Promises.First(p => p.Function == function && p.IsBroken).Counterexample!;
}
