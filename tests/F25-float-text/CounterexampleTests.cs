using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;
using static Agni.Tests.FloatText.SampleTests;

namespace Agni.Tests.FloatText;

internal static class CounterexampleTests
{
    private const string Any = "*";

    [Test]
    private static async Task Decimal_and_text_samples_are_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        (string Label, string SourceOrSample, string Function, string Promise, string Inputs)[] rows =
        [
            ("FB1: clamp with x < lo lets NaN through, after every finite input",
                "fb1",
                "clamp", "ensures result >= lo and result <= hi", "x = NaN, lo = 0.0, hi = 0.0"),
            ("FB2: a square is not at least zero for NaN",
                "fb2", "sq", "ensures result >= 0.0", "x = NaN"),
            ("FB3: adding one does not grow 2^53",
                "fb3", "inc", "ensures result > x", "x = 9007199254740992.0"),
            ("FB4: x == x is false for NaN",
                "fb4", "same", "ensures result", "x = NaN"),
            ("FB5: closed sum differs from 0.3", "fb5", "sum", "ensures result == 0.3", ""),
            ("FB6: decimal addition is not associative",
                "fb6", "assoc", "ensures result", Any),
            ("FB7: doubling Infinity does not grow",
                "fb7", "dbl", "ensures result > x", "x = Infinity"),
            ("FB8: 1.0 / -0.0 is -Infinity",
                "fb8", "inv", "ensures result > 0.0", "x = -0.0"),
            ("FB10: ratio without its upper bound",
                "fb10",
                "ratio", "ensures result >= 0.0 and result <= 1.0", "part = Infinity, whole = Infinity"),
            ("FR1: (a + b) - b is not a",
                "fr1", "back", "ensures result", "a = 1.0, b = 9007199254740992.0"),
            ("FR3: 0.0 == -0.0 but their inverses differ",
                "fr3", "f", "ensures 1.0 / x == 1.0 / y", "x = 0.0, y = -0.0"),
            ("a decimal field of a record",
                "record Holder {\n    x: Float\n    n: Int\n}\n\nfn field(h: Holder) -> Bool\n    ensures result\n{\n    return h.x == h.x\n}\n", "field", "ensures result", "h = Holder(x: NaN, n: 0)"),
            ("a decimal range type tries its own bound",
                "type Small = Float where value >= 0.0 and value <= 10.0\n\nfn small(x: Small) -> Float\n    ensures result < 10.0\n{\n    return x\n}\n", "small", "ensures result < 10.0", "x = 10.0"),
            ("TB1: join_bad",
                "tb1", "join_bad", "ensures result.length > a.length", "a = \"\", b = \"\""),
            ("TB3: the empty text does not start with a",
                "tb3", "starts", "ensures result", "t = \"\""),
            ("TB4: shortest texts first, letters first",
                "tb4", "cmp", "ensures result <= 0", "a = \"a\", b = \"\""),
            ("TB5: a text written into another",
                "tb5", "has", "ensures result.contains(b)", "a = \"\", b = \"a\""),
            ("TB6: accents are compared exactly", "tb6", "accent", "ensures result", ""),
            ("a text written in the function is tried",
                "fn hasx(t: Text) -> Bool\n    ensures result\n{\n    return not t.contains(\"xyz\")\n}\n", "hasx", "ensures result", "t = \"xyz\""),
            ("D-438: a promise that stops at its own text index",
                "fn firsttwo(t: Text) -> Text\n    ensures t[0..2].length == 2\n{\n    return t\n}\n", "firsttwo", "ensures t[0..2].length == 2", "t = \"\""),
            ("a NaN list item breaks a square at least zero",
                "fn first_positive(xs: List<Float>) -> Float\n    requires xs.length > 0\n    ensures result >= 0.0\n{\n    return xs[0] * xs[0]\n}\n", "first_positive", "ensures result >= 0.0", "xs = [NaN]"),
            ("a NaN list item leaves a pair unsorted",
                "fn sorted_pair(xs: List<Float>) -> List<Float>\n    requires xs.length == 2\n    ensures is_sorted(result)\n{\n    if xs[0] <= xs[1] {\n        return xs\n    }\n    return [xs[1], xs[0]]\n}\n", "sorted_pair", "ensures is_sorted(result)", "xs = [0.0, NaN]"),
            ("a written decimal list item outside the requires",
                "fn ftotal(xs: List<Float>) -> Int\n    requires forall x in xs: x >= 0.0 and x <= 1000.0\n{\n    return xs.length\n}\n\nfn main() {\n    print(\"{ftotal([1.5, 2000.0])}\")\n}\n", "ftotal", "requires forall x in xs: x >= 0.0 and x <= 1000.0", ""),
            ("a whole number and a decimal together",
                "fn mixed(n: Int, x: Float) -> Float\n    requires n > 3 and n < 5\n    ensures result > x\n{\n    return x + n.to_float()\n}\n", "mixed", "ensures result > x", "n = 4, x = 4.611686018427388e18"),
        ];
        List<string> failures = [];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string source = row.SourceOrSample.Contains('\n')
                    ? row.SourceOrSample
                    : await SampleAsync(row.SourceOrSample, cancellationToken).ConfigureAwait(false);
                VerificationReport report = row.Inputs.Length == 0
                    ? await VerifyAsync(source, cancellationToken).ConfigureAwait(false)
                    : await CheckAsync(source, cancellationToken).ConfigureAwait(false);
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
                failures.Add($"{row.Label}: {failure.Message}");
            }
        }

        string roundSource = await SampleAsync("fb9", cancellationToken).ConfigureAwait(false);
        VerificationReport round = await CheckAsync(roundSource, cancellationToken).ConfigureAwait(false);
        OverflowVerdict fit = ProvedKit.Overflows(round, "r").Single();
        Check.True(fit.IsBroken, "FB9: the .round() fit check is Broken: " + fit.Reason);
        Check.Equal("x = 9.223372036854776e18", fit.Counterexample!.Shown, "FB9 inputs");
        Check.Contains("it overflows when run with x = 9.223372036854776e18", fit.Reason);
        Check.Contains("decimal does not fit in a whole number in (9.223372036854776e18).round()", fit.Counterexample.Stop);

        Check.Equal(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
