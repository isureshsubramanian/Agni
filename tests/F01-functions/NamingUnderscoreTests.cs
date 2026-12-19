using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class NamingUnderscoreTests
{
    [Test]
    private static Task Underscores_in_names_and_rename_fixes(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "D196 two underscores in a row are refused with a fix",
                "let a__b = 1\nprint(\"{a__b}\")",
                CheckBody,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Contains("Write 'a_b'", d.Message);
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "D196 a leading underscore is refused with a fix",
                "fn twice(_x: Int) -> Int {\n    return _x * 2\n}\n",
                CheckText,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
                    Check.Contains("Write 'x'", d.Message);
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "D196 functions and loop values are checked",
                "fn total_() -> Int {\n    return 1\n}\nfn main() {\n    print(\"{total_()}\")\n}\n",
                CheckText,
                static function =>
                {
                    Check.Contains("Write 'total'", Only(function, DiagnosticCodes.NameStyle).Message);
                    Accepted(CheckText(ApplySafeFixes(function)));
                    CheckedFile loop = CheckBody("for i_ in 1..3 {\n    print(\"{i_}\")\n}");
                    Check.Contains("Write 'i'", Only(loop, DiagnosticCodes.NameStyle).Message);
                }),
            (
                "D196 a lone underscore keeps its meaning",
                "let _ = 3",
                CheckBody,
                static file =>
                {
                    Accepted(file);
                    Accepted(CheckBody("let a_b = 1\nprint(\"{a_b}\")"));
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "D196 the fix is not safe when it cannot be trusted",
                static () =>
                {
                    Diagnostic exported = RejectedWith(IntentLine + "pub fn count_() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
                    Check.True(!exported.Fixes.Single().IsMachineSafe, "a pub name is used by other files");
                    CheckedFile taken = CheckBody("let count = 1\nlet count_ = 2\nprint(\"{count}{count_}\")");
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
