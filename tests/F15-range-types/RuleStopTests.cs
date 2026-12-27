using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RuleStopTests
{
    private sealed record RuleCase(
        string Label,
        string Source,
        DiagnosticCodeInfo? Code = null,
        string? AcceptedSource = null,
        string? Message = null);

    [Test(Smoke = true)]
    private static Task Range_rules_follow_promise_and_stop_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("promise rules", RangeCheckTests.A_rule_follows_the_promise_rules),
                ("possible stops", Rules_and_their_calls_are_checked_for_possible_stops),
            ], cancellationToken);

    private static async Task Rules_and_their_calls_are_checked_for_possible_stops(CancellationToken cancellationToken)
    {
        RuleCase[] cases =
        [
            new("expression Square", "type Square = Int where value * value > 0\n", DiagnosticCodes.RangeRuleMayStop, Message: "Add an earlier guard"),
            new("expression Share", "type Share = Int where 10 / value > 1\n", DiagnosticCodes.RangeRuleMayStop, Message: "Add an earlier guard"),
            new("expression Remainder", "type Division = Int where value / -1 == 0\n", DiagnosticCodes.RangeRuleMayStop, "type Remainder = Int where value % -1 == 0\n", "Add an earlier guard"),
            new("expression Negate", "type Negate = Int where -value > 0\n", DiagnosticCodes.RangeRuleMayStop, Message: "Add an earlier guard"),
            new("expression Late", "type Late = Int where value * value > 0 and value <= 10\n", DiagnosticCodes.RangeRuleMayStop, Message: "Add an earlier guard"),
            new("expression RightShift", "type Valid = Int where value >> value == 0\n", DiagnosticCodes.RangeRuleMayStop),
            new("expression LeftShift", "type Valid = Int where value << value == 0\n", DiagnosticCodes.RangeRuleMayStop),
            new("expression LateShiftGuard", "type Valid = Int where value << value == 0 and value >= 0 and value <= 63\n", DiagnosticCodes.RangeRuleMayStop),
            new("expression VariableRemainder", "type Valid = Int where 10 % value == 0\n", DiagnosticCodes.RangeRuleMayStop),
            new("expression NegativeOneDivision", "type Valid = Int where value / -1 == 0\n", DiagnosticCodes.RangeRuleMayStop),
            new("expression NegativeShift", "type Valid = Int where value << -1 == 0\n", DiagnosticCodes.ShiftCountOutOfRange),
            new("expression TooLargeShift", "type Valid = Int where value >> 64 == 0\n", DiagnosticCodes.ShiftCountOutOfRange),
            new("expression Guard", "type Guard = Int where value != 0 and 10 / value > 1\n"),
            new("expression Bound", "type Bound = Int where value >= 0 and value <= 1000 and value * value < 500000\n"),
            new("expression NegateGuard", "type NegateGuard = Int where value != -9223372036854775808 and -value > 0\n"),
            new("expression Written", "type Written = Int where 2 * 3 > 0\n"),
            new("expression Float", "type Ratio = Float where value / 0.0 > 1.0\n"),
            new("expression GuardedShift", "type Valid = Int where value >= 0 and value <= 31 and value << value == 0\n"),
            new("expression ImpossibleShift", "type Valid = Int where value >= 0 and value <= -3000000000 and (1 << value) > 0\n", DiagnosticCodes.RangeRuleNeverHolds),
            new("expression WrittenShiftZero", "type Valid = Int where value << 0 == 0\n"),
            new("expression WrittenShiftMax", "type Valid = Int where value >> 63 == 0\n"),
            new("expression WrittenRemainder", "type Valid = Int where value % 3 == 0\n"),
            new("expression NegativeOneRemainder", "type Valid = Int where value % -1 == 0\n"),
            new("call Safe", "fn helper(n: Int) -> Bool {\nreturn n > 0\n}\ntype Valid = Int where helper(value)\n"),
            new("call Chain", "fn other(n: Int) -> Bool { return n > 0 }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n"),
            new("call Guard", "fn helper(n: Int) -> Bool {\nreturn n != 0 and 10 / n > 0\n}\ntype Valid = Int where helper(value)\n"),
            new("call IfGuard", "fn helper(n: Int) -> Bool {\n if n != 0 { return 10 / n > 0 }\n return false\n}\ntype Valid = Int where helper(value)\n"),
            new("call FloatArithmetic", "fn helper(n: Float) -> Bool { return n / 0.0 > 1.0 }\ntype Valid = Float where helper(value)\n"),
            new("call GuardedShift", "fn helper(n: Int) -> Bool { return n >= 0 and n <= 63 and n << n == 0 }\ntype Valid = Int where helper(value)\n"),
            new("call WrittenShiftZero", "fn helper(n: Int) -> Bool { return n << 0 == 0 }\ntype Valid = Int where helper(value)\n"),
            new("call WrittenShiftMax", "fn helper(n: Int) -> Bool { return n >> 63 == 0 }\ntype Valid = Int where helper(value)\n"),
            new("call WrittenRemainder", "fn helper(n: Int) -> Bool { return n % 3 == 0 }\ntype Valid = Int where helper(value)\n"),
            new("call NegativeOneRemainder", "fn helper(n: Int) -> Bool { return n % -1 == 0 }\ntype Valid = Int where helper(value)\n"),
            new("call Division", "fn helper(n: Int) -> Bool {\nreturn 10 / n > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Overflow", "fn helper(n: Int) -> Bool {\nreturn n + 1 > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Loop", "fn helper(n: Int) -> Bool {\nwhile n > 0 { break }\nreturn true\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Recursive", "fn helper(n: Int) -> Bool {\nreturn helper(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Indirect", "fn other(n: Int) -> Bool { return helper(n) }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Index", "fn helper(n: Int) -> Bool {\nlet xs = [1]\nreturn xs[n] > 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Unwrap", "fn helper(n: Int) -> Bool {\nlet x: Int? = None\nreturn x.unwrap() > n\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Requires", "fn other(n: Int) -> Bool\n requires n > 0\n{ return true }\nfn helper(n: Int) -> Bool {\nreturn other(n)\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call Assert", "fn helper(n: Int) -> Bool {\nassert n > 0\nreturn true\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call RightShift", "fn helper(n: Int) -> Bool { return n >> n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call LeftShift", "fn helper(n: Int) -> Bool { return n << n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call NegativeShift", "fn helper(n: Int) -> Bool {\n    let k = 0 - 1\n    return n << k == 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call TooLargeShift", "fn helper(n: Int) -> Bool {\n    let k = 60 + 4\n    return n >> k == 0\n}\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call LateShiftGuard", "fn helper(n: Int) -> Bool { return n << n == 0 and n >= 0 and n <= 63 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call VariableRemainder", "fn helper(n: Int) -> Bool { return 10 % n == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
            new("call NegativeOneDivision", "fn helper(n: Int) -> Bool { return n / -1 == 0 }\ntype Valid = Int where helper(value)\n", DiagnosticCodes.RangeRuleCallMayStop),
        ];

        foreach (RuleCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (row.AcceptedSource is not null)
            {
                NoErrors(row.AcceptedSource, row.Label);
            }

            if (row.Code is null)
            {
                NoErrors(row.Source, row.Label);
                continue;
            }

            Diagnostic error = OnlyError(row.Source, row.Code, row.Label);
            if (row.Message is not null)
            {
                Check.True(error.Message.Contains(row.Message, StringComparison.Ordinal), $"{row.Label}: expected '{row.Message}' in {error.Message}");
            }
        }
    }
}
