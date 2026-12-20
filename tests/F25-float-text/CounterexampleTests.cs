using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.FloatText;

internal static class CounterexampleTests
{
    private const string Any = "*";

    [Test]
    private static async Task Decimal_and_text_samples_are_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, string Inputs)[] rows =
        [
            ("FB1: clamp with x < lo lets NaN through, after every finite input",
                "fn clamp(x: Float, lo: Float, hi: Float) -> Float\n    requires lo <= hi\n    ensures result >= lo and result <= hi\n{\n    if x < lo {\n        return lo\n    }\n    if x > hi {\n        return hi\n    }\n    return x\n}\n",
                "clamp", "ensures result >= lo and result <= hi", "x = NaN, lo = 0.0, hi = 0.0"),
            ("FB2: a square is not at least zero for NaN",
                "fn sq(x: Float) -> Float\n    ensures result >= 0.0\n{\n    return x * x\n}\n", "sq", "ensures result >= 0.0", "x = NaN"),
            ("FB3: adding one does not grow 2^53",
                "fn inc(x: Float) -> Float\n    requires x == x\n    ensures result > x\n{\n    return x + 1.0\n}\n", "inc", "ensures result > x", "x = 9007199254740992.0"),
            ("FB4: x == x is false for NaN",
                "fn same(x: Float) -> Bool\n    ensures result\n{\n    return x == x\n}\n", "same", "ensures result", "x = NaN"),
            ("FB6: decimal addition is not associative",
                "fn assoc(a: Float, b: Float, c: Float) -> Bool\n    ensures result\n{\n    return (a + b) + c == a + (b + c)\n}\n", "assoc", "ensures result", Any),
            ("FB7: doubling Infinity does not grow",
                "fn dbl(x: Float) -> Float\n    requires x >= 1.0\n    ensures result > x\n{\n    return x * 2.0\n}\n", "dbl", "ensures result > x", "x = Infinity"),
            ("FB8: 1.0 / -0.0 is -Infinity",
                "fn inv(x: Float) -> Float\n    requires x >= 0.0\n    ensures result > 0.0\n{\n    return 1.0 / x\n}\n", "inv", "ensures result > 0.0", "x = -0.0"),
            ("FB10: ratio without its upper bound",
                "fn ratio(part: Float, whole: Float) -> Float\n    requires part >= 0.0 and whole > 0.0\n    requires part <= whole\n    ensures result >= 0.0 and result <= 1.0\n{\n    return part / whole\n}\n",
                "ratio", "ensures result >= 0.0 and result <= 1.0", "part = Infinity, whole = Infinity"),
            ("FR1: (a + b) - b is not a",
                "fn back(a: Float, b: Float) -> Bool\n    ensures result\n{\n    return (a + b) - b == a\n}\n", "back", "ensures result", "a = 1.0, b = 9007199254740992.0"),
            ("FR3: 0.0 == -0.0 but their inverses differ",
                "fn f(x: Float, y: Float) -> Float\n    requires x == y\n    ensures 1.0 / x == 1.0 / y\n{\n    return x\n}\n", "f", "ensures 1.0 / x == 1.0 / y", "x = 0.0, y = -0.0"),
            ("a decimal field of a record",
                "record Holder {\n    x: Float\n    n: Int\n}\n\nfn field(h: Holder) -> Bool\n    ensures result\n{\n    return h.x == h.x\n}\n", "field", "ensures result", "h = Holder(x: NaN, n: 0)"),
            ("a decimal range type tries its own bound",
                "type Small = Float where value >= 0.0 and value <= 10.0\n\nfn small(x: Small) -> Float\n    ensures result < 10.0\n{\n    return x\n}\n", "small", "ensures result < 10.0", "x = 10.0"),
            ("TB1: join_bad",
                "fn join_bad(a: Text, b: Text) -> Text\n    ensures result.length > a.length\n{\n    return \"{a}{b}\"\n}\n", "join_bad", "ensures result.length > a.length", "a = \"\", b = \"\""),
            ("TB3: the empty text does not start with a",
                "fn starts(t: Text) -> Bool\n    ensures result\n{\n    return t.starts_with(\"a\")\n}\n", "starts", "ensures result", "t = \"\""),
            ("TB4: shortest texts first, letters first",
                "fn cmp(a: Text, b: Text) -> Int\n    ensures result <= 0\n{\n    return compare_text(a, b)\n}\n", "cmp", "ensures result <= 0", "a = \"a\", b = \"\""),
            ("TB5: a text written into another",
                "fn has(a: Text, b: Text) -> Text\n    ensures result.contains(b)\n{\n    return \"{a}\"\n}\n", "has", "ensures result.contains(b)", "a = \"\", b = \"a\""),
            ("a text written in the function is tried",
                "fn hasx(t: Text) -> Bool\n    ensures result\n{\n    return not t.contains(\"xyz\")\n}\n", "hasx", "ensures result", "t = \"xyz\""),
            ("D-438: a promise that stops at its own text index",
                "fn firsttwo(t: Text) -> Text\n    ensures t[0..2].length == 2\n{\n    return t\n}\n", "firsttwo", "ensures t[0..2].length == 2", "t = \"\""),
            ("a whole number and a decimal together",
                "fn mixed(n: Int, x: Float) -> Float\n    requires n > 3 and n < 5\n    ensures result > x\n{\n    return x + n.to_float()\n}\n", "mixed", "ensures result > x", "n = 4, x = 4.611686018427388e18"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = await CheckAsync(row.Source, cancellationToken).ConfigureAwait(false);
                if (row.Inputs == Any)
                {
                    PromiseVerdict verdict = ProvedKit.Promise(report, row.Function, row.Promise);
                    Check.True(verdict.IsBroken && !verdict.Proved, "Broken with some failing inputs: " + verdict.Reason);
                }
                else
                {
                    IsBroken(report, row.Function, row.Promise, row.Inputs);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }

        VerificationReport round = await CheckAsync("fn r(x: Float) -> Int\n    requires x >= 0.0\n{\n    return x.round()\n}\n", cancellationToken).ConfigureAwait(false);
        OverflowVerdict fit = ProvedKit.Overflows(round, "r").Single();
        Check.True(fit.IsBroken, "FB9: the .round() fit check is Broken: " + fit.Reason);
        Check.Equal("x = 9.223372036854776e18", fit.Counterexample!.Shown, "FB9 inputs");
        Check.Contains("it overflows when run with x = 9.223372036854776e18", fit.Reason);
        Check.Contains("decimal does not fit in a whole number in (9.223372036854776e18).round()", fit.Counterexample.Stop);

        VerificationReport honest = await CheckAsync(
            "fn keep(x: Float) -> Float\n    requires x == x\n    ensures result == x\n{\n    return x\n}\n\nfn dist(a: Float, b: Float, c: Float) -> Bool\n    ensures result\n{\n    return a * (b + c) == a * b + a * c\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProvedKit.IsProved(honest, "keep", "ensures result == x");
        PromiseVerdict distributive = ProvedKit.Promise(honest, "dist", "ensures result");
        Check.True(!distributive.Proved, "FR2 is never Proved");
        Check.True(!distributive.IsBroken || distributive.Counterexample!.Stop.Contains("dist broke its promise", StringComparison.Ordinal), "FR2 is Broken only by a real run");
    }
}
