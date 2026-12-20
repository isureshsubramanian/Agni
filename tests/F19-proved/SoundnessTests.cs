using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class SoundnessTests
{
    [Test(FullGate = true)]
    private static async Task No_promise_that_a_real_input_breaks_is_ever_proved(CancellationToken cancellationToken)
    {
        var random = new Random(19);
        int proved = 0;
        int programs = 40;
        for (int n = 0; n < programs; n++)
        {
            int lowA = random.Next(-6, 6);
            int lowB = random.Next(-6, 6);
            string body = Expression(random, 2);
            string other = Expression(random, 1);
            string compare = new[] { "<=", "<", "==", ">=", ">", "!=" }[random.Next(6)];
            string extra = random.Next(3) == 0 ? " or result " + new[] { "<=", ">=" }[random.Next(2)] + " " + random.Next(-5, 6).ToString(CultureInfo.InvariantCulture) : string.Empty;
            string ensures = "result " + compare + " " + other + extra;
            string source =
                "fn f(a: Int, b: Int) -> Int\n"
                + $"    requires a >= {lowA} and a <= {lowA + 4}\n"
                + $"    requires b >= {lowB} and b <= {lowB + 4}\n"
                + $"    ensures {ensures}\n"
                + "{\n"
                + $"    var x = {body}\n"
                + "    if a < b {\n"
                + $"        x = x + {random.Next(-3, 4).ToString(CultureInfo.InvariantCulture)}\n"
                + "    }\n"
                + "    return x\n"
                + "}\n";
            CoreProgram program = CoreKit.Lower(source, "sound.agni");
            VerificationReport report = Verifier.Verify(program, cancellationToken);
            PromiseVerdict verdict = report.Promises.Single(p => p.Promise.Kind == CorePromiseKind.Ensures);
            if (!verdict.Proved)
            {
                continue;
            }

            proved++;
            for (long a = lowA; a <= lowA + 4; a++)
            {
                for (long b = lowB; b <= lowB + 4; b++)
                {
                    CoreRunResult run = await CoreInterpreter.CallAsync(program, "f", [a, b], TextWriter.Null, null, cancellationToken).ConfigureAwait(false);
                    Check.True(
                        run.Outcome == CoreRunOutcome.Finished,
                        $"Proved but f({a}, {b}) stops: {run.StopMessage}\n{source}");
                }
            }
        }

        Check.True(proved >= 5, $"some of the random promises are proved ({proved} of {programs})");
    }

    private static string Expression(Random random, int depth)
    {
        if (depth == 0 || random.Next(3) == 0)
        {
            return random.Next(3) switch
            {
                0 => "a",
                1 => "b",
                _ => random.Next(-9, 10).ToString(CultureInfo.InvariantCulture),
            };
        }

        string left = Expression(random, depth - 1);
        string right = Expression(random, depth - 1);
        return random.Next(5) switch
        {
            0 => $"({left} + {right})",
            1 => $"({left} - {right})",
            2 => $"({left} * {random.Next(-3, 4).ToString(CultureInfo.InvariantCulture)})",
            3 => $"({left} / {new[] { 2, 3, -2, 5 }[random.Next(4)].ToString(CultureInfo.InvariantCulture)})",
            _ => $"({left} % {new[] { 2, 3, -4, 7 }[random.Next(4)].ToString(CultureInfo.InvariantCulture)})",
        };
    }
}
