using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Lemmas;

internal static class LemmaCheckTests
{
    private const string Pos = "lemma pos(n: Int)\n    requires n > 0\n    ensures n >= 1\n{\n}\n\n";

    private static CheckedFile CheckAt(string path, string text) => Checker.Check(Parser.Parse(new SourceFile(path, text)));

    [Test(Smoke = true)]
    private static async Task A_lemma_with_requires_ensures_and_a_proof_body_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            LemmaKit.SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    if n > 0 {\n        let m = n - 1\n        same(m)\n        assert slow_double(m) == m * 2\n    }\n}\n"));
    }

    [Test]
    private static async Task A_lemma_called_on_its_own_line_in_a_function_and_a_test_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Pos + "fn f(n: Int) -> Int\n    requires n > 0\n{\n    pos(n)\n    return n\n}\n\ntest \"t\" {\n    pos(3)\n    assert f(3) == 3\n}\n"));
    }

    [Test(Smoke = true)]
    private static async Task A_lemma_used_as_a_value_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Pos + "fn main() {\n    let f = pos\n}\n", DiagnosticCodes.LemmaCallPlace);
        Check.Equal("pos", Underlined(error), "underlined");
    }

    [Test]
    private static async Task Lemma_calls_in_bindings_and_inline_functions_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Name, string Source, string UnderlinedCall, string? DiscardSource)[] rows =
        [
            ("binding", Pos + "fn main() {\n    let y = pos(3)\n    print(\"done\")\n}\n", "pos(3)",
             Pos + "fn main() {\n    let _ = pos(3)\n}\n"),
            ("inline function", Pos + "fn main() {\n    let g = fn(x: Int) -> Int {\n        pos(x)\n        return x\n    }\n    print(\"{g(1)}\")\n}\n", "pos(x)", null),
        ];

        foreach (var (name, source, underlinedCall, discardSource) in rows)
        {
            try
            {
                Diagnostic error = RejectedWith(source, DiagnosticCodes.LemmaCallPlace);
                Check.Equal(underlinedCall, Underlined(error), "underlined");
                if (discardSource is not null)
                {
                    RejectedWith(discardSource, DiagnosticCodes.LemmaCallPlace);
                }
            }
            catch (CheckFailedException error)
            {
                throw new CheckFailedException($"{name}: {error.Message}", error);
            }
        }
    }

    [Test]
    private static async Task A_lemma_inside_a_promise_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(Pos + "fn f(n: Int) -> Int\n    requires n > 0\n    ensures result >= 1 and pos(n)\n{\n    return n\n}\n");
        Check.True(file.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.LemmaCallPlace.Code), "AGNI3180 is reported: " + Codes(file));
    }

    [Test]
    private static async Task A_lemma_body_that_does_something_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("lemma noisy(n: Int)\n    ensures n == n\n{\n    print(\"hi\")\n}\n", DiagnosticCodes.LemmaBodyStep);
        Check.Equal("print(\"hi\")", Underlined(error), "underlined");
    }

    [Test]
    private static async Task A_lemma_with_a_result_type_or_pub_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic typed = RejectedWith("lemma typed(n: Int) -> Int\n    ensures n == n\n{\n}\n", DiagnosticCodes.LemmaHeader);
        Check.Equal("-> Int", Underlined(typed), "underlined");
        CheckedFile open = CheckText(IntentLine + "pub lemma open_one(n: Int)\n    ensures n == n\n{\n}\n");
        Check.True(open.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.LemmaHeader.Code), "pub is refused: " + Codes(open));
    }

    [Test]
    private static async Task A_calc_chain_that_goes_both_up_and_down_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = BodyRejectedWith("    let a = 1\n    calc { a <= a + 1 >= a }", DiagnosticCodes.CalcStep);
        Check.Equal(">=", Underlined(error), "underlined");
    }

    [Test]
    private static async Task A_calc_chain_over_text_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let a = \"x\"\n    calc { a == a }");
        Check.True(file.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.CalcStep.Code), "AGNI3183 is reported: " + Codes(file));
    }

    [Test(Smoke = true)]
    private static async Task A_hole_is_a_warning_that_prints_the_goal_and_what_is_known(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    if n > 3 {\n        let m = n - 1\n        ??\n    }\n}\n");
        Check.True(!file.HasErrors, "a hole is not an error: " + Codes(file));
        Diagnostic hole = Only(file, DiagnosticCodes.ProofHole);
        Check.Equal(Severity.Warning, hole.Severity, "severity");
        Check.Equal("Proof hole in lemma 'l'. Still to prove here: n * 2 == n + n. Known here: n >= 0; n > 3; m == n - 1.", hole.Message);
    }

    [Test]
    private static async Task A_single_question_mark_hole_gets_a_machine_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("lemma l(n: Int)\n    ensures n == n\n{\n    ?\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.HoleSpelling);
        Check.True(error.Fixes.Any(static f => f.IsMachineSafe), "the fix is machine-safe");
        FixResult fixedText = FixApplier.Apply(file.Tree.File, file.AllDiagnostics);
        Check.Equal("lemma l(n: Int)\n    ensures n == n\n{\n    ??\n}\n", fixedText.Text, "fixed text");
        Check.True(!CheckText(fixedText.Text).HasErrors, "the fixed lemma checks");
    }

    [Test]
    private static async Task A_proof_file_may_hold_lemmas_and_plain_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckAt("sums.proof.agni", LemmaKit.SlowDouble + "lemma zero(n: Int)\n    requires n == 0\n    ensures slow_double(n) == 0\n{\n}\n"));
    }

    [Test]
    private static async Task A_proof_file_refuses_main_and_tests(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckAt("sums.proof.agni", Pos + "fn main() {\n    pos(1)\n}\n\ntest \"t\" {\n    pos(2)\n}\n");
        Check.Equal(2, file.AllDiagnostics.Count(static d => d.Code == DiagnosticCodes.ProofFileContent.Code), "main and the test are refused: " + Codes(file));
    }
}
