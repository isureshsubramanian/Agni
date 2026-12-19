using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class NamingUnderscoreTests
{
    [Test(Smoke = true)]
    private static async Task D196_a_trailing_underscore_is_refused_with_a_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let count_ = 1\nprint(\"{count_}\")");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Equal("count_", Underlined(d));
        Check.Contains("Write 'count'", d.Message);
        Check.True(d.Fixes.Single().IsMachineSafe, "one spelling is meant");
        Check.Equal(2, d.Fixes.Single().Edits.Count, "the declaration and the use");
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D196_two_underscores_in_a_row_are_refused_with_a_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("let a__b = 1\nprint(\"{a__b}\")");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Contains("Write 'a_b'", d.Message);
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D196_a_leading_underscore_is_refused_with_a_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn twice(_x: Int) -> Int {\n    return _x * 2\n}\n");
        Diagnostic d = Only(file, DiagnosticCodes.NameStyle);
        Check.Contains("Write 'x'", d.Message);
        Accepted(CheckText(ApplySafeFixes(file)));
    }

    [Test]
    private static async Task D196_functions_and_loop_values_are_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile function = CheckText("fn total_() -> Int {\n    return 1\n}\nfn main() {\n    print(\"{total_()}\")\n}\n");
        Check.Contains("Write 'total'", Only(function, DiagnosticCodes.NameStyle).Message);
        Accepted(CheckText(ApplySafeFixes(function)));
        CheckedFile loop = CheckBody("for i_ in 1..3 {\n    print(\"{i_}\")\n}");
        Check.Contains("Write 'i'", Only(loop, DiagnosticCodes.NameStyle).Message);
    }

    [Test]
    private static async Task D196_the_fix_is_not_safe_when_it_cannot_be_trusted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic exported = RejectedWith(IntentLine + "pub fn count_() -> Int {\n    return 1\n}\n", DiagnosticCodes.NameStyle);
        Check.True(!exported.Fixes.Single().IsMachineSafe, "a pub name is used by other files");
        CheckedFile taken = CheckBody("let count = 1\nlet count_ = 2\nprint(\"{count}{count_}\")");
        Diagnostic clash = taken.Diagnostics.Single(x => x.Code == DiagnosticCodes.NameStyle.Code);
        Check.True(!clash.Fixes.Single().IsMachineSafe, "the new name is already used");
    }

    [Test]
    private static async Task D196_a_lone_underscore_keeps_its_meaning(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("let _ = 3"));
        Accepted(CheckBody("let a_b = 1\nprint(\"{a_b}\")"));
    }
}
