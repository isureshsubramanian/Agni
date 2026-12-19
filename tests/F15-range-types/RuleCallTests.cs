using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RuleCallTests
{
    [Test(Smoke = true)]
    private static async Task Rule_calls_that_cannot_stop_are_allowed(CancellationToken cancellationToken)
    {
        (string Label, string Source)[] cases =
        [
            ("Safe", "fn helper(n: Int) -> Bool {\nreturn n > 0\n}\ntype Valid = Int where helper(value)\n"),
            ("Chain", "fn other(n: Int) -> Bool { return n > 0 }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n"),
            ("Guard", "fn helper(n: Int) -> Bool {\nreturn n != 0 and 10 / n > 0\n}\ntype Valid = Int where helper(value)\n"),
            ("IfGuard", "fn helper(n: Int) -> Bool {\n if n != 0 { return 10 / n > 0 }\n return false\n}\ntype Valid = Int where helper(value)\n"),
            ("FloatArithmetic", "fn helper(n: Float) -> Bool { return n / 0.0 > 1.0 }\ntype Valid = Float where helper(value)\n"),
            ("GuardedShift", "fn helper(n: Int) -> Bool { return n >= 0 and n <= 63 and n << n == 0 }\ntype Valid = Int where helper(value)\n"),
            ("WrittenShiftZero", "fn helper(n: Int) -> Bool { return n << 0 == 0 }\ntype Valid = Int where helper(value)\n"),
            ("WrittenShiftMax", "fn helper(n: Int) -> Bool { return n >> 63 == 0 }\ntype Valid = Int where helper(value)\n"),
            ("WrittenRemainder", "fn helper(n: Int) -> Bool { return n % 3 == 0 }\ntype Valid = Int where helper(value)\n"),
            ("NegativeOneRemainder", "fn helper(n: Int) -> Bool { return n % -1 == 0 }\ntype Valid = Int where helper(value)\n"),
        ];

        foreach (var row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            NoErrors(row.Source, row.Label);
        }
    }

    [Test]
    private static async Task Rule_calls_that_may_stop_are_refused(CancellationToken cancellationToken)
    {
        (string Label, string Source)[] cases =
        [
            ("Division", "fn helper(n: Int) -> Bool {\nreturn 10 / n > 0\n}\ntype Valid = Int where helper(value)\n"),
            ("Overflow", "fn helper(n: Int) -> Bool {\nreturn n + 1 > 0\n}\ntype Valid = Int where helper(value)\n"),
            ("Loop", "fn helper(n: Int) -> Bool {\nwhile n > 0 { break }\nreturn true\n}\ntype Valid = Int where helper(value)\n"),
            ("Recursive", "fn helper(n: Int) -> Bool {\nreturn helper(n)\n}\ntype Valid = Int where helper(value)\n"),
            ("Indirect", "fn other(n: Int) -> Bool { return helper(n) }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n"),
            ("Index", "fn helper(n: Int) -> Bool {\nlet xs = [1]\nreturn xs[n] > 0\n}\ntype Valid = Int where helper(value)\n"),
            ("Unwrap", "fn helper(n: Int) -> Bool {\nlet x: Int? = None\nreturn x.unwrap() > n\n}\ntype Valid = Int where helper(value)\n"),
            ("Requires", "fn other(n: Int) -> Bool\n requires n > 0\n{ return true }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n"),
            ("Assert", "fn helper(n: Int) -> Bool {\nassert n > 0\nreturn true\n}\ntype Valid = Int where helper(value)\n"),
            ("RightShift", "fn helper(n: Int) -> Bool { return n >> n == 0 }\ntype Valid = Int where helper(value)\n"),
            ("LeftShift", "fn helper(n: Int) -> Bool { return n << n == 0 }\ntype Valid = Int where helper(value)\n"),
            ("NegativeShift", "fn helper(n: Int) -> Bool {\n    let k = 0 - 1\n    return n << k == 0\n}\ntype Valid = Int where helper(value)\n"),
            ("TooLargeShift", "fn helper(n: Int) -> Bool {\n    let k = 60 + 4\n    return n >> k == 0\n}\ntype Valid = Int where helper(value)\n"),
            ("LateShiftGuard", "fn helper(n: Int) -> Bool { return n << n == 0 and n >= 0 and n <= 63 }\ntype Valid = Int where helper(value)\n"),
            ("VariableRemainder", "fn helper(n: Int) -> Bool { return 10 % n == 0 }\ntype Valid = Int where helper(value)\n"),
            ("NegativeOneDivision", "fn helper(n: Int) -> Bool { return n / -1 == 0 }\ntype Valid = Int where helper(value)\n"),
        ];

        foreach (var row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            OnlyError(row.Source, DiagnosticCodes.RangeRuleCallMayStop, row.Label);
        }
    }
}
