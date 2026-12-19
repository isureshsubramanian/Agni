using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Bounded;

internal static partial class BoundedDifferentialTests
{
    private const int Bound = 4;

    private static readonly long[] Edges =
    [
        long.MinValue, long.MinValue + 1, -(1L << 62), -1000, -1, 0, 1, 9, 1000, 1L << 62, long.MaxValue - 1, long.MaxValue,
    ];

    private static readonly string[] Promises =
    [
        "ensures result >= a",
        "ensures result != 7",
        "ensures result <= b + 10",
        "ensures result > a - 100",
    ];

    [Test(FullGate = true)]
    private static async Task No_run_within_the_bound_stops_where_Proved_or_Bounded_was_claimed(CancellationToken cancellationToken)
    {
        var random = new Random(23);
        int claimed = 0;
        for (int n = 0; n < 30; n++)
        {
            string source = Program(random);
            CoreProgram program = CoreKit.Lower(source, "diff.agni");
            VerificationReport report = await Fallbacks.BoundedChecks.VerifyAsync(program, Bound, runMain: true, cancellationToken).ConfigureAwait(false);
            var sites = new HashSet<string>(
                report.Overflows.Where(static o => o.Proved || o.IsBounded).Select(o => Verifier.Where(program, o.Operation.Span)),
                StringComparer.Ordinal);
            var promises = new HashSet<string>(
                report.Promises.Where(static p => p.Proved || p.IsBounded).Select(static p => p.Promise.Text),
                StringComparer.Ordinal);
            claimed += sites.Count + promises.Count;
            foreach (long a in Edges)
            {
                foreach (long b in Edges)
                {
                    CoreRunResult run = await CoreInterpreter.CallAsync(program, "f", [a, b], TextWriter.Null, new CoreRunLimits { StepBudget = 20_000 }, cancellationToken)
                        .ConfigureAwait(false);
                    if (run.Outcome == CoreRunOutcome.Finished || run.StopMessage is not { } message)
                    {
                        continue;
                    }

                    Match overflow = OverflowAt().Match(message);
                    string where = overflow.Success ? "line " + overflow.Groups[1].Value + ", column " + overflow.Groups[2].Value : string.Empty;
                    Check.True(!sites.Contains(where), $"f({a}, {b}) stops at an operation claimed safe within the bound: {message}\n{source}");
                    Match broke = BrokePromise().Match(message);
                    Check.True(!broke.Success || !promises.Contains(broke.Groups[1].Value), $"f({a}, {b}) breaks a promise claimed within the bound: {message}\n{source}");
                }
            }
        }

        Check.True(claimed >= 30, $"the programs have Proved or Bounded claims to test ({claimed})");
    }

    private static string Program(Random random)
    {
        string[] picks = ["a", "b", "k", "1", "2", "-3"];
        string Pick() => picks[random.Next(picks.Length)];
        var text = new StringBuilder();
        text.Append("fn f(a: Int, b: Int) -> Int\n    ").Append(Promises[random.Next(Promises.Length)]).Append("\n{\n");
        text.Append("    var t = ").Append(random.Next(2) == 0 ? "a" : "b").Append('\n');
        text.Append("    var k = 0\n");
        text.Append("    while k < ").Append(random.Next(0, Bound).ToString(CultureInfo.InvariantCulture)).Append(" {\n");
        for (int i = random.Next(1, 3); i > 0; i--)
        {
            text.Append(random.Next(3) switch
            {
                0 => "        t = t + " + Pick() + "\n",
                1 => "        t = t - " + Pick() + "\n",
                _ => "        if t < " + Pick() + " {\n            t = t + 1\n        }\n",
            });
        }

        text.Append("        k = k + 1\n    }\n    return t\n}\n");
        return text.ToString();
    }

    [GeneratedRegex(@"whole-number overflow in .* at diff\.agni:(\d+):(\d+)")]
    private static partial Regex OverflowAt();

    [GeneratedRegex(@"stopped the program: \S+ broke its promise (.*) at diff\.agni")]
    private static partial Regex BrokePromise();
}
