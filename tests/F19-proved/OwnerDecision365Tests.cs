using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class OwnerDecision365Tests
{
    private const string Proved = "Proved";

    private const string Broken = "Broken";

    private static string Relies(string line) => "it relies on '" + line + "', which is not proved";

    private const string Callee = "fn take(a: Int) -> Int\n    requires a > 5\n    requires a > 0\n{\n    return a\n}\n\n";

    [Test]
    private static async Task A_promise_line_uses_an_earlier_line_only_when_that_line_is_proved(CancellationToken cancellationToken)
    {
        (string Source, string Function, string Line, string Expected)[] rows =
        [
            ("fn f(a: Int) -> Int\n    ensures result > 5\n    ensures result > 0\n{\n    return a\n}\n", "f", "ensures result > 5", Broken),
            ("fn f(a: Int) -> Int\n    ensures result > 5\n    ensures result > 0\n{\n    return a\n}\n", "f", "ensures result > 0", Broken),
            ("fn f(a: Int) -> Int\n    ensures result > 5\n    ensures result > 5\n{\n    return a\n}\n", "f", "ensures result > 5", Broken),
            ("fn f(a: Int) -> Int\n    requires a > 0\n    ensures result > 5\n    ensures result > 0\n{\n    return a\n}\n", "f", "ensures result > 0", Proved),
            ("fn f(a: Int) -> Int\n    requires a > 10\n    ensures result > 5\n    ensures result > 0\n{\n    return a\n}\n", "f", "ensures result > 0", Proved),
            ("fn f(a: Int) -> Int\n    ensures result > 5\n    ensures result > 3\n    ensures result > 0\n{\n    return a\n}\n", "f", "ensures result > 0", Broken),
            ("fn f(a: Int) -> Int\n    requires a >= 0 and a <= 100\n    ensures result > 5\n    ensures result > 9\n{\n    return a\n}\n", "f", "ensures result > 9", Broken),
            ("fn f(xs: List<Int>) -> Int\n    requires xs.length <= 1000\n    ensures result == xs.length\n    ensures result <= 1000\n{\n    var n = 0\n    for x in xs {\n        n = n + 1\n    }\n    return n\n}\n", "f", "ensures result <= 1000", Relies("ensures result == xs.length")),
            (Callee + "fn g(x: Int) -> Int {\n    return take(x)\n}\n", "take", "requires a > 5", Broken),
            (Callee + "fn g(x: Int) -> Int {\n    return take(x)\n}\n", "take", "requires a > 0", Broken),
            (Callee + "fn g(x: Int) -> Int\n    requires x > 0\n{\n    return take(x)\n}\n", "take", "requires a > 0", Proved),
            (Callee + "fn g(x: Int) -> Int\n    requires x > 7\n{\n    return take(x)\n}\n", "take", "requires a > 0", Proved),
        ];
        foreach ((string source, string function, string line, string expected) in rows)
        {
            VerificationReport report = await Replayed.CounterexampleKit.CheckAsync(source, cancellationToken).ConfigureAwait(false);
            var verdicts = report.Promises.Where(p => string.Equals(p.Function, function, StringComparison.Ordinal) && string.Equals(p.Promise.Text, line, StringComparison.Ordinal)).ToList();
            Check.True(verdicts.Count > 0, "'" + line + "' of " + function + " has a verdict in:\n" + source);
            foreach (PromiseVerdict verdict in verdicts)
            {
                string shown = verdict.Proved ? Proved : verdict.IsBroken ? Broken + " (" + verdict.Counterexample!.Shown + ", " + verdict.Counterexample.Stop + ", " + verdict.Reason + ")" : "not sure: " + verdict.Reason;
                string what = "'" + line + "' of " + function + " is " + expected + ", but it is " + shown + ", in:\n" + source;
                switch (expected)
                {
                    case Proved:
                        Check.True(verdict.Proved, what);
                        break;
                    case Broken:
                        Check.True(verdict.IsBroken && !verdict.Proved, what);
                        break;
                    default:
                        Check.True(!verdict.Proved && !verdict.IsBroken, what);
                        Check.True(verdict.Reason.StartsWith(expected, StringComparison.Ordinal), what);
                        break;
                }
            }

            EveryProofPassesTheKernel(report);
        }
    }
}
