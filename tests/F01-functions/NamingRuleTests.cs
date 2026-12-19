using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class NamingRuleTests
{
    [Test]
    private static Task Capitalisation_in_names_and_rename_fixes(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D120 a capital inside a function name is renamed everywhere",
                "fn countItems() -> Int {\n    return 1\n}\nfn main() {\n    let n = countItems()\n    print(\"{n}\")\n}\n",
                CheckText,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Contains("Write 'count_items'", d.Message);
                    Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the call");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "D120 parameters and loop values are checked",
                "fn twice(theNumber: Int) -> Int {\n    return theNumber * 2\n}\n",
                CheckText,
                static parameter =>
                {
                    Check.Contains("Write 'the_number'", Only(parameter, DiagnosticCodes.NameStyle).Message);
                    Accepted(CheckText(ApplySafeFixes(parameter)));

                    CheckedFile loop = CheckBody("for eachNumber in 1..3 {\n    print(\"{eachNumber}\")\n}");
                    Check.Contains("Write 'each_number'", Only(loop, DiagnosticCodes.NameStyle).Message);
                    Accepted(CheckText(ApplySafeFixes(loop)));
                }),
            (
                "D120 underscores and digits in lower case names stay accepted",
                "let count = 1\nlet a_b = 2\nlet item2 = 3\nlet x_1 = 4\nprint(\"{count}{a_b}{item2}{x_1}\")",
                CheckBody,
                Accepted),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "D120 the fix is not safe when it cannot be trusted",
                static () =>
                {
                    Diagnostic shouting = BodyRejectedWith("let myID = 3\nprint(\"{myID}\")", DiagnosticCodes.NameStyle);
                    Check.True(shouting.Fixes.Count == 0, "two capitals in a row have no single spelling");

                    Diagnostic exported = RejectedWith(IntentLine + "pub fn countItems() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
                    Check.True(!exported.Fixes.Single().IsMachineSafe, "a pub name is used by other files");

                    CheckedFile taken = CheckBody("let my_value = 1\nlet myValue = 2\nprint(\"{my_value}{myValue}\")");
                    Diagnostic clash = taken.Diagnostics.Single(x => x.Code == DiagnosticCodes.NameStyle.Code);
                    Check.True(!clash.Fixes.Single().IsMachineSafe, "the new name is already used");
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "D120 a capital inside a value name is an error with a fix",
                static () =>
                {
                    CheckedFile file = CheckBody("let myValue = 1\nprint(\"{myValue}\")");
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Equal(Severity.Error, d.Severity);
                    Check.Equal("myValue", Underlined(d));
                    Check.Contains("Write 'my_value'", d.Message);
                    Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
                    Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the use");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }
}
