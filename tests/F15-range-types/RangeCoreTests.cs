using Agni.Core;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeCoreTests
{
    private const string Uses = "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn twice(q: Quantity) -> Int {\n    return cost(q) + cost(q)\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Range_rules_and_conversions_lower_to_the_expected_checks(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("elided check", A_value_already_of_the_type_is_never_checked_again),
            ("rule helper", The_rule_becomes_one_helper_function_and_the_type_is_listed_for_the_prover),
            ("result choice", The_checked_conversion_is_a_choice_between_ok_and_err),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task A_value_already_of_the_type_is_never_checked_again(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Quantity + Uses + "fn main() {\n    let n = 7\n    let q: Quantity = n\n    print(\"{twice(q)} {cost(q)}\")\n}\n");
        string twice = CoreKit.Printed(program, "twice");
        Check.True(!twice.Contains("check rangerule", StringComparison.Ordinal), "no rule check where a Quantity is handed on:\n" + twice);
        string main = CoreKit.Printed(program, "main");
        Check.Equal(1, CountOf(main, "check rangerule"), "only the plain n is checked in main:\n" + main);
        Check.Contains("check rangerule (call Quantity$rule n)", main);
    }

    private static async Task The_rule_becomes_one_helper_function_and_the_type_is_listed_for_the_prover(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Quantity + Uses + "fn one() -> Quantity {\n    return 1\n}\n\nfn main() {\n    print(\"{cost(3)}\")\n}\n");
        CoreRangeType range = program.RangeTypes.Single();
        Check.Equal("Quantity", range.Name, "name");
        Check.Equal(CoreType.IntType, range.Base, "the type is an Int underneath");
        Check.Equal("Quantity$rule", range.Helper, "helper");
        Check.Equal(Rule, range.Rule, "rule text");
        CoreFunction helper = program.FindFunction("Quantity$rule")!;
        Check.Equal("value", string.Join(", ", helper.Parameters.Select(p => p.Name)), "the helper takes the value");
        Check.Equal(CoreType.Bool, helper.ReturnType, "the helper gives a Bool");
        Check.True(!helper.IsPublic, "the helper is not public");
        CoreFunction cost = program.FindFunction("cost")!;
        Check.Equal("Quantity", cost.Parameters[0].RangeType, "the parameter remembers its range type");
        Check.Equal(CoreType.IntType, cost.Parameters[0].Type, "and is an Int on .NET");
        Check.Equal("Quantity", program.FindFunction("one")!.ReturnRange, "a function remembers that it gives back a Quantity");
    }

    private static async Task The_checked_conversion_is_a_choice_between_ok_and_err(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Quantity + "fn read(n: Int) -> Result<Quantity, Text> {\n    return Quantity.from(n)\n}\n");
        string read = CoreKit.Printed(program, "read");
        Check.Contains("Quantity$rule n", read);
        Check.Contains("Ok", read);
        Check.Contains("the value does not fit Quantity where " + Rule, read);
        Check.True(!read.Contains("check", StringComparison.Ordinal), "the conversion never stops the program:\n" + read);
    }

    private static int CountOf(string text, string part)
    {
        int count = 0;
        int at = text.IndexOf(part, StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal);
        }

        return count;
    }
}
