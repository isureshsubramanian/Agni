using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RuleCallTests
{
    [Test]
    private static async Task Safe(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("fn helper(n: Int) -> Bool {\nreturn n > 0\n}\ntype Valid = Int where helper(value)\n");
    }

    [Test]
    private static async Task Division(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nreturn 10 / n > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Overflow(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nreturn n + 1 > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Loop(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nwhile n > 0 { break }\nreturn true\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Recursive(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nreturn helper(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Indirect(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn other(n: Int) -> Bool { return helper(n) }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Index(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nlet xs = [1]\nreturn xs[n] > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Unwrap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nlet x: Int? = None\nreturn x.unwrap() > n\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Requires(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn other(n: Int) -> Bool\n requires n > 0\n{ return true }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static async Task Chain(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("fn other(n: Int) -> Bool { return n > 0 }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n");
    }

    [Test]
    private static async Task Guard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("fn helper(n: Int) -> Bool {\nreturn n != 0 and 10 / n > 0\n}\ntype Valid = Int where helper(value)\n");
    }

    [Test]
    private static async Task Assert(CancellationToken cancellationToken)
    {
        await Task.Yield();
        OnlyError("fn helper(n: Int) -> Bool {\nassert n > 0\nreturn true\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }

    [Test]
    private static Task Conversion(CancellationToken cancellationToken) =>
        RunsAsync("rulecall", "fn positive(n: Int) -> Bool { return n > 0 }\ntype Positive = Int where positive(value)\nfn main() {\n    match Positive.from(0) {\n        Ok(n) => print(\"unexpected\")\n        Err(problem) => print(\"error\")\n    }\n}\n", "error\n", cancellationToken);

    [Test]
    private static async Task IfGuard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("fn helper(n: Int) -> Bool {\n if n != 0 { return 10 / n > 0 }\n return false\n}\ntype Valid = Int where helper(value)\n");
    }

    [Test]
    private static async Task FloatArithmetic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        NoErrors("fn helper(n: Float) -> Bool { return n / 0.0 > 1.0 }\ntype Valid = Float where helper(value)\n");
    }
    [Test]
    private static async Task GuardedShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("fn helper(n: Int) -> Bool { return n >= 0 and n <= 63 and n << n == 0 }\ntype Valid = Int where helper(value)\n");
    }
    [Test]
    private static async Task RightShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool { return n >> n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task LeftShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool { return n << n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task WrittenShiftZero(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("fn helper(n: Int) -> Bool { return n << 0 == 0 }\ntype Valid = Int where helper(value)\n");
    }
    [Test]
    private static async Task WrittenShiftMax(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("fn helper(n: Int) -> Bool { return n >> 63 == 0 }\ntype Valid = Int where helper(value)\n");
    }
    [Test]
    private static async Task NegativeShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool {\n    let k = 0 - 1\n    return n << k == 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task TooLargeShift(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool {\n    let k = 60 + 4\n    return n >> k == 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task LateShiftGuard(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool { return n << n == 0 and n >= 0 and n <= 63 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task WrittenRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("fn helper(n: Int) -> Bool { return n % 3 == 0 }\ntype Valid = Int where helper(value)\n");
    }
    [Test]
    private static async Task VariableRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool { return 10 % n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
    [Test]
    private static async Task NegativeOneRemainder(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors("fn helper(n: Int) -> Bool { return n % -1 == 0 }\ntype Valid = Int where helper(value)\n");
    }
    [Test]
    private static async Task NegativeOneDivision(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError("fn helper(n: Int) -> Bool { return n / -1 == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop);
    }
}
