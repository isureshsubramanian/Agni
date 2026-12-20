using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class NamingUnderscoreTests
{
    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "D196 a trailing underscore is refused with a fix",
                static () =>
                {
                    CheckedFile file = CheckBody("let count_ = 1\nprint(\"{count_}\")");
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Equal("count_", Underlined(d));
                    Check.Contains("Write 'count'", d.Message);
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
