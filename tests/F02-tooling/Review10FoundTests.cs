using Agni.Diagnostics;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Review10FoundTests
{
    [Test(FullGate = true)]
    private static Task Cli_parser_diagnostics_and_recovery(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unknown character in boolean expression", Unknown_character_does_not_cascade_into_boolean_type_error),
                ("misspelled assert produces one error", Misspelled_assert_produces_one_error),
                ("empty case parentheses are rejected", Empty_case_parentheses_are_rejected),
                ("nearby parser recovery", Nearby_parser_recovery),
            ],
            cancellationToken);

    private static async Task Unknown_character_does_not_cascade_into_boolean_type_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var file = CoreKit.Checked("fn f() -> Bool {\n return 1 >=☃ 0 and true\n}\n");
        Check.Equal(1, file.AllDiagnostics.Count(d => d.Severity == Severity.Error), "one error for one inserted character");
    }

    private static async Task Misspelled_assert_produces_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var file = CoreKit.Checked("test \"a\" {\n assertt true\n}\n");
        Check.Equal(1, file.AllDiagnostics.Count(d => d.Severity == Severity.Error), "one error for one keyword typo");
    }

    private static async Task Empty_case_parentheses_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Check.True(CoreKit.Checked("choice A { B() }\n").HasErrors, "case parentheses require at least one field");
    }


    private static async Task Nearby_parser_recovery(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        foreach (string source in new[]
        {
            "fn f() -> Bool {\n return 2 <=☃ 3 or false\n}\n",
            "test \"b\" {\n asert false\n}\n",
            "choice Shape { Empty(), Full(n: Int) }\n"
        })
        {
            Check.Equal(1, CoreKit.Checked(source).AllDiagnostics.Count(d => d.Severity == Severity.Error));
        }
    }
}
