using System.Globalization;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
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

    [Test]
    private static async Task A_value_that_differs_per_item_of_a_forall_never_gives_a_wrong_proof(CancellationToken cancellationToken)
    {
        const string Compare = "    ensures result\n{\n    return xs[0] == xs[1]\n}\n\n";
        const string TwoItems = "    requires xs.length == 2\n";
        var wrong = new List<string>();
        foreach ((string label, string source) in (ValueTuple<string, string>[])
        [
            (
                "a helper without promises",
                "fn label(i: Int) -> Int {\n    return i\n}\n\nfn f(xs: List<Int>) -> Bool\n" + TwoItems
                + "    requires forall i in 0..2: xs[i] == label(i)\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1])}\")\n}\n"
            ),
            (
                "a field of a record in a list",
                "record Row {\n    cents: Int\n}\n\nfn f(xs: List<Int>, rows: List<Row>) -> Bool\n" + TwoItems
                + "    requires rows.length == 2\n    requires forall i in 0..2: xs[i] == rows[i].cents\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1], [Row(cents: 0), Row(cents: 1)])}\")\n}\n"
            ),
            (
                "a value found in a map",
                "fn f(xs: List<Int>, m: Map<Int, Int>) -> Bool\n" + TwoItems
                + "    requires forall i in 0..2: m.get(i) == Some(xs[i])\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1], [0: 0, 1: 1])}\")\n}\n"
            ),
            (
                "a value found in a list",
                "fn f(xs: List<Int>, ys: List<Int>) -> Bool\n" + TwoItems
                + "    requires forall i in 0..2: ys.get(i) == Some(xs[i])\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1], [0, 1])}\")\n}\n"
            ),
            (
                "not exists over a field of a record in a list",
                "record Row {\n    cents: Int\n}\n\nfn f(xs: List<Int>, rows: List<Row>) -> Bool\n" + TwoItems
                + "    requires rows.length == 2\n    requires not (exists i in 0..2: xs[i] != rows[i].cents)\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1], [Row(cents: 0), Row(cents: 1)])}\")\n}\n"
            ),
            (
                "an exists inside a forall",
                "fn pick(i: Int) -> Int {\n    return if i > 0 { 1 } else { 0 }\n}\n\nfn f(xs: List<Int>) -> Bool\n" + TwoItems
                + "    requires forall x in xs: exists j in 0..2: x == pick(j)\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1])}\")\n}\n"
            ),
            (
                "a helper with an ensures",
                "fn label(i: Int) -> Int\n    ensures result >= 0\n{\n    return if i > 0 { i } else { 0 }\n}\n\nfn f(xs: List<Int>) -> Bool\n" + TwoItems
                + "    requires forall i in 0..2: xs[i] == label(i)\n" + Compare
                + "fn main() {\n    print(\"{f([0, 1])}\")\n}\n"
            ),
        ])
        {
            CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken, path: "f21.agni").ConfigureAwait(false);
            Check.Contains("f broke its promise ensures result", run.Result.StopMessage ?? "(finished)");
            VerificationReport report = LoopKit.Verify(source, cancellationToken);
            if (report.Promises.Single(static p => p.Function == "f" && p.Promise.Kind == CorePromiseKind.Ensures).Proved)
            {
                wrong.Add(label + ": 'ensures result' is Proved, but running the program breaks it");
            }
        }

        Check.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }
}
