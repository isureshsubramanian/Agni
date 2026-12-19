using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class NamingRuleTests
{
    [Test(Smoke = true)]
    private static async Task D120_a_capital_inside_a_value_name_is_an_error_with_a_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let myValue = 1\nprint(\"{myValue}\")");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Equal(Severity.Error, d.Severity);
        Check.Equal("myValue", Underlined(d));
        Check.Contains("Write 'my_value'", d.Message);
        Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
        Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the use");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D120_a_capital_inside_a_function_name_is_renamed_everywhere(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn countItems() -> Int {\n    return 1\n}\nfn main() {\n    let n = countItems()\n    print(\"{n}\")\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Contains("Write 'count_items'", d.Message);
        Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the call");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D120_parameters_and_loop_values_are_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile parameter = CheckText("fn twice(theNumber: Int) -> Int {\n    return theNumber * 2\n}\n");
        Check.Contains("Write 'the_number'", Only(parameter, DiagnosticCodes.NameStyle).Message);
        Accepted(CheckText(ApplySafeFixes(parameter)));

        CheckedFile loop = CheckBody("for eachNumber in 1..3 {\n    print(\"{eachNumber}\")\n}");
        Check.Contains("Write 'each_number'", Only(loop, DiagnosticCodes.NameStyle).Message);
        Accepted(CheckText(ApplySafeFixes(loop)));
    }

    [Test]
    private static async Task D120_the_fix_is_not_safe_when_it_cannot_be_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic shouting = BodyRejectedWith("let myID = 3\nprint(\"{myID}\")", DiagnosticCodes.NameStyle);
        Check.True(shouting.Fixes.Count == 0, "two capitals in a row have no single spelling");

        Diagnostic exported = RejectedWith(IntentLine + "pub fn countItems() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
        Check.True(!exported.Fixes.Single().IsMachineSafe, "a pub name is used by other files");

        CheckedFile taken = CheckBody("let my_value = 1\nlet myValue = 2\nprint(\"{my_value}{myValue}\")");
        Diagnostic clash = taken.Diagnostics.Single(x => x.Code == DiagnosticCodes.NameStyle.Code);
        Check.True(!clash.Fixes.Single().IsMachineSafe, "the new name is already used");
    }

    [Test]
    private static async Task D120_underscores_and_digits_in_lower_case_names_stay_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("let count = 1\nlet a_b = 2\nlet item2 = 3\nlet x_1 = 4\nprint(\"{count}{a_b}{item2}{x_1}\")"));
    }
}
