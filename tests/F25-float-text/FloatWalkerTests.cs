using Agni.Obligations;
using Agni.Runtime;
using Agni.Tests.Proved;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.FloatText;

internal static class FloatWalkerTests
{
    private const string Holder = "record Holder {\n    x: Float\n    n: Int\n}\n\n";

    private const string Main = "fn main() {\n    print(\"ok\")\n}\n";

    [Test]
    private static Task Decimal_promises_become_pattern_terms_and_nothing_wrong_is_proved(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, string Promise, bool Proved, string Reason)[] rows =
        [
            ("clamp (F1): order of plain decimals is linear on their values", "fn clamp(x: Float, lo: Float, hi: Float) -> Float\n    requires lo <= hi\n    ensures result >= lo and result <= hi\n{\n    if not (x >= lo) {\n        return lo\n    }\n    if x > hi {\n        return hi\n    }\n    return x\n}\n", "clamp", "ensures result >= lo and result <= hi", true, ""),
            ("cap (F9): a written decimal is its pattern and its value", "fn cap(x: Float) -> Float\n    requires x == x\n    ensures result <= 1.0e308\n{\n    if x > 1.0e308 {\n        return 1.0e308\n    }\n    return x\n}\n", "cap", "ensures result <= 1.0e308", true, ""),
            ("x == x says x is not NaN", "fn keep(x: Float) -> Float\n    requires x == x\n    ensures result == x\n{\n    return x\n}\n", "keep", "ensures result == x", true, ""),
            ("a NaN input breaks result == x", "fn keep(x: Float) -> Float\n    ensures result == x\n{\n    return x\n}\n", "keep", "ensures result == x", false, ""),
            ("FB4: x == x is not always true", "fn same(x: Float) -> Bool\n    ensures result\n{\n    return x == x\n}\n", "same", "ensures result", false, ""),
            ("-0.0 equals 0.0 and is at least 0.0", "fn zero() -> Float\n    ensures result == 0.0 and result >= 0.0 and not (result < 0.0)\n{\n    return -0.0\n}\n", "zero", "ensures result == 0.0 and result >= 0.0 and not (result < 0.0)", true, ""),
            ("above the largest double is above zero", "fn big(x: Float) -> Bool\n    requires x > 1.0e308\n    ensures result\n{\n    return x > 0.0\n}\n", "big", "ensures result", true, ""),
            ("FB1: clamp with x < lo lets NaN through", "fn clamp(x: Float, lo: Float, hi: Float) -> Float\n    requires lo <= hi\n    ensures result >= lo and result <= hi\n{\n    if x < lo {\n        return lo\n    }\n    if x > hi {\n        return hi\n    }\n    return x\n}\n", "clamp", "ensures result >= lo and result <= hi", false, ""),
            ("FR3: equal decimals are not substituted (0.0 and -0.0)", "fn f(x: Float, y: Float) -> Float\n    requires x == y\n    ensures 1.0 / x == 1.0 / y\n{\n    return x\n}\n", "f", "ensures 1.0 / x == 1.0 / y", false, Limits.FloatRounding),
            ("abs (F2): -x flips the sign bit, and its value follows from the kernel's decimal rules", "fn abs_value(x: Float) -> Float\n    requires x == x\n    ensures result >= 0.0\n{\n    if x < 0.0 {\n        return -x\n    }\n    return x\n}\n", "abs_value", "ensures result >= 0.0", true, ""),
            ("circle area (F3): a product of finite decimals keeps its sign through rounding", "fn circle_area(r: Float) -> Float\n    requires r == r\n    ensures result >= 0.0\n{\n    return 3.141592653589793 * r * r\n}\n", "circle_area", "ensures result >= 0.0", true, ""),
            ("FR1: (a + b) - b == a is never proved", "fn back(a: Float, b: Float) -> Bool\n    ensures result\n{\n    return (a + b) - b == a\n}\n", "back", "ensures result", false, Limits.FloatRounding),
            ("FB5: 0.1 + 0.2 == 0.3 is never proved", "fn sum() -> Float\n    ensures result == 0.3\n{\n    return 0.1 + 0.2\n}\n", "sum", "ensures result == 0.3", false, Limits.FloatRounding),
            ("0.0 / 0.0 is NaN, so result == result is never proved", "fn nan() -> Float\n    ensures result == result\n{\n    return 0.0 / 0.0\n}\n", "nan", "ensures result == result", false, Limits.FloatRounding),
            ("a remainder has its own reason", "fn rest(x: Float) -> Float\n    requires x >= 0.0\n    ensures result >= 0.0\n{\n    return x % 2.0\n}\n", "rest", "ensures result >= 0.0", false, Limits.FloatRemainder),
            ("whole_again (F8): .to_float() of a whole number up to 2^53 is exact and .round() gives it back", "fn whole_again(n: Int) -> Int\n    requires n >= -9007199254740992 and n <= 9007199254740992\n    ensures result == n\n{\n    return n.to_float().round()\n}\n", "whole_again", "ensures result == n", true, ""),
            ("ratio (F4): a quotient of ordered finite decimals stays between 0.0 and 1.0", "fn ratio(part: Float, whole: Float) -> Float\n    requires part >= 0.0 and whole > 0.0 and part <= whole and whole <= 1.0e308\n    ensures result >= 0.0 and result <= 1.0\n{\n    return part / whole\n}\n", "ratio", "ensures result >= 0.0 and result <= 1.0", true, ""),
            ("area (F5): a product of bounded decimals stays bounded", "fn area(w: Float, h: Float) -> Float\n    requires w >= 0.0 and w <= 1.0e6 and h >= 0.0 and h <= 1.0e6\n    ensures result >= 0.0 and result <= 1.0e12\n{\n    return w * h\n}\n", "area", "ensures result >= 0.0 and result <= 1.0e12", true, ""),
            ("later (F6): rounding keeps the order of sums", "fn later(a: Float, b: Float) -> Float\n    requires a <= b and a >= -1.0e300 and b <= 1.0e300\n    ensures result <= b + 0.5\n{\n    return a + 0.5\n}\n", "later", "ensures result <= b + 0.5", true, ""),
            ("third (F10): 1.0 / 3.0 is worked out exactly by the kernel", "fn third() -> Float\n    ensures result > 0.33 and result < 0.34\n{\n    return 1.0 / 3.0\n}\n", "third", "ensures result > 0.33 and result < 0.34", true, ""),
            ("FB10: ratio without the upper bound on whole is never proved", "fn ratio(part: Float, whole: Float) -> Float\n    requires part >= 0.0 and whole > 0.0 and part <= whole\n    ensures result >= 0.0 and result <= 1.0\n{\n    return part / whole\n}\n", "ratio", "ensures result >= 0.0 and result <= 1.0", false, ""),
            ("FB8: 1.0 / -0.0 is negative, so 1.0 / x > 0.0 is never proved", "fn inverse(x: Float) -> Float\n    requires x >= 0.0\n    ensures result > 0.0\n{\n    return 1.0 / x\n}\n", "inverse", "ensures result > 0.0", false, ""),
            ("FB7: twice an infinity is not above it", "fn twice(x: Float) -> Float\n    requires x >= 1.0\n    ensures result > x\n{\n    return x * 2.0\n}\n", "twice", "ensures result > x", false, ""),
            ("is_nan and is_finite are pattern ranges: a sum of finite decimals is never NaN", "fn add(a: Float, b: Float) -> Float\n    requires a.is_finite() and b.is_finite()\n    ensures not result.is_nan()\n{\n    return a + b\n}\n", "add", "ensures not result.is_nan()", true, ""),
            ("a sum of finite decimals can overflow, so is_finite is never proved", "fn add(a: Float, b: Float) -> Float\n    requires a.is_finite() and b.is_finite()\n    ensures result.is_finite()\n{\n    return a + b\n}\n", "add", "ensures result.is_finite()", false, ""),
            ("a record field keeps its decimal value", Holder + "fn first(h: Holder) -> Float\n    requires h.x >= 1.0\n    ensures result >= 1.0\n{\n    return h.x\n}\n", "first", "ensures result >= 1.0", true, ""),
            ("a record with a NaN field is not equal to itself", Holder + "fn same(h: Holder) -> Bool\n    ensures result\n{\n    return h == h\n}\n", "same", "ensures result", false, ""),
            ("a record with a number field is equal to itself", Holder + "fn same(h: Holder) -> Bool\n    requires h.x == h.x\n    ensures result\n{\n    return h == h\n}\n", "same", "ensures result", true, ""),
            ("a list item keeps its decimal value", "fn head(xs: List<Float>) -> Float\n    requires xs.length > 0 and xs[0] >= 1.0\n    ensures result >= 1.0\n{\n    return xs[0]\n}\n", "head", "ensures result >= 1.0", true, ""),
            ("a written list holds its decimals, whose value waits for the kernel's eval", "fn pick() -> Float\n    ensures result == 2.5\n{\n    let xs = [1.5, 2.5]\n    return xs[1]\n}\n", "pick", "ensures result == 2.5", false, ""),
            ("a written list holds its decimals in order", "fn pick(x: Float) -> Float\n    ensures result == x or result != result\n{\n    let xs = [1.5, x]\n    return xs[1]\n}\n", "pick", "ensures result == x or result != result", true, ""),
            ("a pushed decimal is the last item", "fn grow(xs: List<Float>, x: Float) -> Float\n    requires x > 0.0\n    ensures result > 0.0\n{\n    var ys = xs\n    mut ys.push(x)\n    return ys[ys.length - 1]\n}\n", "grow", "ensures result > 0.0", true, ""),
            ("forall over decimal items", "fn low(xs: List<Float>) -> Float\n    requires xs.length > 0 and (forall x in xs: x >= 2.0)\n    ensures result >= 2.0\n{\n    return xs[0]\n}\n", "low", "ensures result >= 2.0", true, ""),
            ("a text range rule is a fact", "type Code = Text where value.length == 3\n\nfn code_prefix(c: Code) -> Text\n    ensures result.length == 1\n{\n    return c[0..1]\n}\n", "code_prefix", "ensures result.length == 1", true, ""),
            ("a joined text contains its parts", "fn greet(name: Text) -> Text\n    ensures result.starts_with(\"Hello, \")\n    ensures result.contains(name)\n{\n    return \"Hello, {name}\"\n}\n", "greet", "ensures result.contains(name)", true, ""),
            ("a long written text's length is never taken on trust", "fn long_text() -> Bool\n    ensures \"" + new string('a', 2000) + "\".length == 1999\n{\n    return true\n}\n", "long_text", "ensures \"" + new string('a', 2000) + "\".length == 1999", false, ""),
            ("the first item of a sorted Float list is a minimum", "fn smallest(xs: List<Float>) -> Float\n    requires xs.length > 0 and is_sorted(xs)\n    ensures forall x in xs: result <= x\n{\n    return xs[0]\n}\n", "smallest", "ensures forall x in xs: result <= x", true, ""),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                VerificationReport report = Verify(row.Source + "\n" + Main, cancellationToken);
                PromiseVerdict verdict = Promise(report, row.Function, row.Promise);
                Check.True(!verdict.IsBroken, "never Broken without a run: " + verdict.Reason);
                if (row.Proved)
                {
                    IsProved(report, row.Function, row.Promise);
                    EveryProofPassesTheKernel(report);
                }
                else
                {
                    NotSure(report, row.Function, row.Promise, row.Reason);
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Round_fit_checks_and_decimal_reasons_have_word_codes(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Function, bool Proved, string Reason)[] rows =
        [
            ("a written decimal fits", "fn lit() -> Int {\n    let x = 2.5\n    return x.round()\n}\n", "lit", true, ""),
            ("-2^63 fits, as the run-time check allows", "fn low() -> Int {\n    let x = -9223372036854775808.0\n    return x.round()\n}\n", "low", true, ""),
            ("2^63 does not fit", "fn high() -> Int {\n    let x = 9223372036854775808.0\n    return x.round()\n}\n", "high", false, Limits.FloatRoundFits),
            ("an unknown input keeps its fit check", "fn r(x: Float) -> Int {\n    return x.round()\n}\n", "r", false, Limits.FloatRoundFits),
            ("a bounded input fits by the kernel's decimal rules", "fn r(x: Float) -> Int\n    requires x >= 0.0 and x <= 100.0\n{\n    return x.round()\n}\n", "r", true, ""),
            ("FB9: a large input never fits by proof", "fn r(x: Float) -> Int\n    requires x >= 0.0\n{\n    return x.round()\n}\n", "r", false, Limits.FloatRoundFits),
            ("a rounded bounded sum fits", "fn r(x: Float) -> Int\n    requires x >= 0.0 and x <= 100.0\n{\n    return (x + 0.5).round()\n}\n", "r", true, ""),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = row.Source + "\n" + Main;
            VerificationReport report = Verify(source, cancellationToken);
            OverflowVerdict check = Overflows(report, row.Function).Single(o => o.Operation.Operation == Agni.Core.CoreOperation.RoundToInt);
            Check.Equal(row.Proved, check.Proved, row.Label + ": " + check.Reason);
            Check.True(!check.IsBroken, row.Label + ": never Broken without a run");
            Check.Contains(row.Reason, check.Reason);
            if (row.Proved)
            {
                EveryProofPassesTheKernel(report);
            }

            Dictionary<string, int> checkedCalls = await CompiledTests.CountCallsAsync(
                "f25roundchecks", source,
                static called => called.DeclaringType == typeof(CheckedProgram) && called.Name == nameof(CheckedProgram.Round),
                cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Proved ? 0 : 1, checkedCalls[row.Function], row.Label + " (compiled fit checks)");
        }

        (string Reason, string Code)[] codes =
        [
            (Limits.FloatRounding, "float-rounding-error"),
            (Limits.FloatRemainder, "float-remainder"),
            (Limits.FloatNegation, "float-negation"),
            (Limits.FloatRoundValue, "float-round-value"),
            (Limits.FloatRoundFits, "float-round-fits"),
        ];
        foreach (var (reason, code) in codes)
        {
            Check.Equal(code, Limits.CodeIn(reason), "the word code of: " + reason);
            Check.Equal(code, Limits.CodeIn("the call on line 3: " + reason), "the word code inside a longer reason");
        }

        Check.Equal<string?>(null, Limits.CodeIn(Limits.DecimalsAndText), "the text reason has no decimal code");
        Check.Equal(codes.Length, Limits.Coded.Select(static c => c.Code).Distinct(StringComparer.Ordinal).Count(), "each code is used once");
    }
}
