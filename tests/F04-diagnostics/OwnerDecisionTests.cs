using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Diagnostics;

internal static class OwnerDecisionTests
{
    [Test(Smoke = true)]
    private static Task Independent_errors_and_binding_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("D-205 two mistakes in one statement", D205_two_independent_mistakes_in_one_statement_are_both_reported),
                ("writes to immutable bindings", OneMistakeTests.Writes_to_immutable_bindings),
                ("misspelling with one use is reported at the use", OneMistakeTests.A_misspelling_with_one_use_is_reported_at_the_use),
            ],
            cancellationToken);

    private static async Task D205_two_independent_mistakes_in_one_statement_are_both_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    print(nosuch(1, zz))");
        Check.Equal("AGNI2001,AGNI2001", Codes(file), "the unknown function and the unknown name");
        Check.Equal("nosuch", Underlined(file.AllDiagnostics.First()), "first");
        Check.Equal("zz", Underlined(file.AllDiagnostics.Last()), "second");
    }

    [Test]
    private static Task Unreachable_lines_and_branch_exits(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("unreachable lines and fixes", Unreachable_lines_and_fixes),
                ("branches without unreachable lines", Branches_without_unreachable_lines),
                ("D-214 all branches leave", D214_an_if_or_match_value_whose_every_branch_leaves_is_refused),
            ],
            cancellationToken);

    private static Task Unreachable_lines_and_fixes(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Lines after return", D207_a_line_after_return_can_never_run_and_the_fix_deletes_it),
                ("Other unconditional exits", D207_lines_after_break_continue_and_an_if_or_match_that_always_leaves_can_never_run),
                ("Only unreachable line diagnostic", D207_a_return_followed_by_a_line_no_longer_says_the_function_can_reach_its_end),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task D207_a_line_after_return_can_never_run_and_the_fix_deletes_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n    print(\"done\")\n    print(\"again\")\n}\n\nfn main() {\n    print(\"{double(4)}\")\n}\n");
        Diagnostic never = Only(file, DiagnosticCodes.LineNeverRuns);
        Check.Contains("This line can never run, because the line above always leaves", never.Message);
        Check.Equal("print(\"done\")", Underlined(never), "the first line that cannot run");
        Check.True(never.Fixes.Single().IsMachineSafe, "deleting the lines is machine-safe");
        string fixedText = ApplySafeFixes(file);
        Check.Equal("fn double(n: Int) -> Int {\n    return n * 2\n}\n\nfn main() {\n    print(\"{double(4)}\")\n}\n", fixedText, "the fix deletes both lines");
        Accepted(CheckText(fixedText));
    }

    private static async Task D207_lines_after_break_continue_and_an_if_or_match_that_always_leaves_can_never_run(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] bodies =
        [
            "    var i = 0\n    while i < 3 {\n        i += 1\n        break\n        print(\"x\")\n    }",
            "    for i in 0..3 {\n        continue\n        print(\"{i}\")\n    }",
            "    var i = 0\n    while i < 3 {\n        i += 1\n        if i == 2 {\n            break\n        } else {\n            continue\n        }\n        print(\"x\")\n    }",
            "    let n = 2\n    while n > 0 {\n        match n {\n            0 => break\n            else => continue\n        }\n        print(\"x\")\n    }",
        ];
        foreach (string body in bodies)
        {
            CheckedFile file = CheckBody(body);
            Diagnostic never = Only(file, DiagnosticCodes.LineNeverRuns);
            Check.Equal("print(", Underlined(never)[..6], "the line that cannot run is underlined");
            Accepted(CheckText(ApplySafeFixes(file)));
        }
    }

    private static async Task D207_a_return_followed_by_a_line_no_longer_says_the_function_can_reach_its_end(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn one() -> Int {\n    return 1\n    print(\"x\")\n}\n\nfn main() {\n    print(\"{one()}\")\n}\n");
        Check.Equal("AGNI2025", Codes(file), "only the line that can never run");
    }

    private static Task Branches_without_unreachable_lines(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Broken block", D207_a_block_broken_by_a_missing_brace_gives_no_follow_on_line_never_runs),
                ("Conditional return without else", D207_an_if_without_else_does_not_always_leave),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task D207_a_block_broken_by_a_missing_brace_gives_no_follow_on_line_never_runs(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn sign(n: Int) -> Int {\n    if n > 0 return 1\n    return 0\n}\n\nfn main() {\n    print(\"{sign(2)}\")\n}\n");
        Check.True(file.AllDiagnostics.All(d => d.Code != DiagnosticCodes.LineNeverRuns.Code), "no AGNI2025 inside a broken block:\n" + DiagnosticText.Format(file.AllDiagnostics));
    }

    private static async Task D207_an_if_without_else_does_not_always_leave(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn f(n: Int) -> Int {\n    if n > 0 {\n        return 1\n    }\n    return 2\n}\n\nfn main() {\n    print(\"{f(1)}\")\n}\n"));
    }

    private static async Task D214_an_if_or_match_value_whose_every_branch_leaves_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic matched = RejectedWith(
            "fn g(n: Int) -> Int {\n    let v = match n {\n        0 => return 5\n        else => return 6\n    }\n    return v\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n",
            DiagnosticCodes.NoValueToUse);
        Check.Contains("Write it as a statement on a line of its own", matched.Message);
        Diagnostic chosen = RejectedWith(
            "fn g(n: Int) -> Int {\n    let v = if n > 0 { return 1 } else { return 2 }\n    return v\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n",
            DiagnosticCodes.NoValueToUse);
        Check.Contains("Write the 'if' as a statement on a line of its own", chosen.Message);
    }

    [Test]
    private static async Task D215_a_written_number_takes_the_Byte_type_in_either_branch(CancellationToken cancellationToken)
    {
        string text = "fn pick(c: Bool, b: Byte) -> Byte {\n    let v = if c { 4 } else { b }\n    let w = if c { b } else { 7 }\n    return if c { v } else { w }\n}\n\nfn main() {\n    let b: Byte = 65\n    print(\"{pick(true, b)} {pick(false, b)}\")\n}\n";
        Accepted(CheckText(text));
        await BehaviourKit.SameAsInterpreterAsync("d215", text, "4 7\n", 0, null, cancellationToken).ConfigureAwait(false);
        Diagnostic first = BodyRejectedWith("    let b: Byte = 1\n    let v = if true { 300 } else { b }\n    print(\"{v}\")", DiagnosticCodes.NumberDoesNotFitByte);
        Check.Equal("300", Underlined(first), "first branch");
        Diagnostic second = BodyRejectedWith("    let b: Byte = 1\n    let v = if true { b } else { 300 }\n    print(\"{v}\")", DiagnosticCodes.NumberDoesNotFitByte);
        Check.Equal("300", Underlined(second), "second branch");
    }
}
