using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;

namespace Agni.Tests.Loops;

internal static class LoopSoundnessTests
{
    [Test(FullGate = true)]
    private static async Task No_loop_promise_that_a_real_input_breaks_is_ever_proved(CancellationToken cancellationToken)
    {
        var random = new Random(21);
        int proved = 0;
        const int Programs = 30;
        for (int n = 0; n < Programs; n++)
        {
            int step = random.Next(1, 4);
            int bound = random.Next(0, 4);
            string compare = new[] { "<=", ">=", "<", "==" }[random.Next(4)];
            string invariant = "total " + compare + " i * " + step.ToString(CultureInfo.InvariantCulture) + (random.Next(2) == 0 ? string.Empty : " + " + bound.ToString(CultureInfo.InvariantCulture));
            string ensures = "result " + new[] { "<=", ">=", "==" }[random.Next(3)] + " n * " + random.Next(1, 4).ToString(CultureInfo.InvariantCulture);
            string measure = new[] { "n - i", "n - i + 1", "i", "n" }[random.Next(4)];
            string source =
                "fn f(n: Int) -> Int\n    requires n >= 0 and n <= 6\n"
                + $"    ensures {ensures}\n"
                + "{\n    var total = 0\n    var i = 0\n    while i < n\n        invariant 0 <= i and i <= n\n"
                + $"        invariant {invariant}\n        decreases {measure}\n"
                + "    {\n"
                + $"        total += {step.ToString(CultureInfo.InvariantCulture)}\n"
                + "        i += 1\n    }\n    return total\n}\n";
            CoreProgram program = LoopKit.Lower(source);
            VerificationReport report = Verifier.Verify(program, cancellationToken);
            bool invariantsProved = report.Loops.Where(static l => l.Promise.IsInvariant).All(static l => l.Proved);
            bool ensuresProved = report.Promises.Single(static p => p.Promise.Kind == CorePromiseKind.Ensures).Proved;
            if (!invariantsProved && !ensuresProved)
            {
                continue;
            }

            proved++;
            for (long input = 0; input <= 6; input++)
            {
                CoreRunResult run = await CoreInterpreter.CallAsync(program, "f", [input], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
                string stop = run.StopMessage ?? string.Empty;
                Check.True(
                    !(invariantsProved && stop.Contains("promise invariant", StringComparison.Ordinal)),
                    $"every invariant is proved, but f({input}) stops: {stop}\n{source}");
                Check.True(
                    !(ensuresProved && stop.Contains("promise ensures", StringComparison.Ordinal)),
                    $"the ensures line is proved, but f({input}) stops: {stop}\n{source}");
            }
        }

        Check.True(proved >= 5, $"some of the random loops are proved ({proved} of {Programs})");
    }
}
