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
    private static Task Lemma_declaration_and_file_forms(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("declarations and calls", Lemma_declarations_and_standalone_calls_are_accepted),
                ("allowed proof-file members", A_proof_file_may_hold_lemmas_and_plain_functions),
                ("disallowed proof-file members", A_proof_file_refuses_main_and_tests),
            ],
            cancellationToken);

    private static async Task Lemma_declarations_and_standalone_calls_are_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source)[] rows =
        [
            ("lemma declaration and body", LemmaKit.SlowDouble + "lemma same(n: Int)\n    requires n >= 0\n    ensures slow_double(n) == n * 2\n    decreases n\n{\n    if n > 0 {\n        let m = n - 1\n        same(m)\n        assert slow_double(m) == m * 2\n    }\n}\n"),
            ("standalone calls in a function and test", Pos + "fn f(n: Int) -> Int\n    requires n > 0\n{\n    pos(n)\n    return n\n}\n\ntest \"t\" {\n    pos(3)\n    assert f(3) == 3\n}\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Accepted(CheckText(row.Source));
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Invalid_lemma_forms(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("value positions", Lemma_calls_are_rejected_in_value_positions),
                ("invalid body, header and calc", Invalid_lemma_bodies_headers_and_calc_steps_are_refused),
            ],
            cancellationToken);

    private static async Task Lemma_calls_are_rejected_in_value_positions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckSource)[] rows =
        [
            ("lemma as a value", Pos + "fn main() {\n    let f = pos\n}\n", static source => CheckUnderlinedCall(source, "pos")),
            ("binding", Pos + "fn main() {\n    let y = pos(3)\n    print(\"done\")\n}\n", static source => CheckUnderlinedCall(source, "pos(3)")),
            ("discard binding", Pos + "fn main() {\n    let _ = pos(3)\n}\n", static source => RejectedWith(source, DiagnosticCodes.LemmaCallPlace)),
            ("inline function", Pos + "fn main() {\n    let g = fn(x: Int) -> Int {\n        pos(x)\n        return x\n    }\n    print(\"{g(1)}\")\n}\n",
                static source => CheckUnderlinedCall(source, "pos(x)")),
            ("inside a promise", Pos + "fn f(n: Int) -> Int\n    requires n > 0\n    ensures result >= 1 and pos(n)\n{\n    return n\n}\n", static source =>
            {
                CheckedFile file = CheckText(source);
                Check.True(file.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.LemmaCallPlace.Code), "AGNI3180 is reported: " + Codes(file));
            }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckSource(row.Source);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }

        static void CheckUnderlinedCall(string source, string underlined)
        {
            Diagnostic error = RejectedWith(source, DiagnosticCodes.LemmaCallPlace);
            Check.Equal(underlined, Underlined(error), "underlined");
        }
    }

    private static async Task Invalid_lemma_bodies_headers_and_calc_steps_are_refused(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("side effect", static async rowToken =>
            {
                await Task.Yield();
                Diagnostic error = RejectedWith("lemma noisy(n: Int)\n    ensures n == n\n{\n    print(\"hi\")\n}\n", DiagnosticCodes.LemmaBodyStep);
                Check.Equal("print(\"hi\")", Underlined(error), "underlined");
            }),
            ("result type and pub", static async rowToken =>
            {
                await Task.Yield();
                Diagnostic typed = RejectedWith("lemma typed(n: Int) -> Int\n    ensures n == n\n{\n}\n", DiagnosticCodes.LemmaHeader);
                Check.Equal("-> Int", Underlined(typed), "underlined");
                CheckedFile open = CheckText(IntentLine + "pub lemma open_one(n: Int)\n    ensures n == n\n{\n}\n");
                Check.True(open.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.LemmaHeader.Code), "pub is refused: " + Codes(open));
            }),
            ("direction change", static async rowToken =>
            {
                await Task.Yield();
                Diagnostic error = BodyRejectedWith("    let a = 1\n    calc { a <= a + 1 >= a }", DiagnosticCodes.CalcStep);
                Check.Equal(">=", Underlined(error), "underlined");
            }),
            ("decimal operands", static async rowToken =>
            {
                await Task.Yield();
                CheckedFile file = CheckBody("    let a = 0.5\n    calc { a == a }");
                Check.True(file.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.CalcStep.Code), "AGNI3183 is reported: " + Codes(file));
            }),
            ("text operands", static async rowToken =>
            {
                await Task.Yield();
                CheckedFile file = CheckBody("    let a = \"x\"\n    calc { a == a }");
                Check.True(file.AllDiagnostics.Any(static d => d.Code == DiagnosticCodes.CalcStep.Code), "AGNI3183 is reported: " + Codes(file));
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Proof_holes_report_goals_and_offer_a_spelling_fix(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] scenarios =
        [
            ("warning and goal", static async rowToken =>
            {
                await Task.Yield();
                CheckedFile file = CheckText("lemma l(n: Int)\n    requires n >= 0\n    ensures n * 2 == n + n\n{\n    if n > 3 {\n        let m = n - 1\n        ??\n    }\n}\n");
                Check.True(!file.HasErrors, "a hole is not an error: " + Codes(file));
                Diagnostic hole = Only(file, DiagnosticCodes.ProofHole);
                Check.Equal(Severity.Warning, hole.Severity, "severity");
                Check.Equal("Proof hole in lemma 'l'. Still to prove here: n * 2 == n + n. Known here: n >= 0; n > 3; m == n - 1.", hole.Message);
            }),
            ("machine-safe fix", static async rowToken =>
            {
                await Task.Yield();
                CheckedFile file = CheckText("lemma l(n: Int)\n    ensures n == n\n{\n    ?\n}\n");
                Diagnostic error = Only(file, DiagnosticCodes.HoleSpelling);
                Check.True(error.Fixes.Any(static f => f.IsMachineSafe), "the fix is machine-safe");
                FixResult fixedText = FixApplier.Apply(file.Tree.File, file.AllDiagnostics);
                Check.Equal("lemma l(n: Int)\n    ensures n == n\n{\n    ??\n}\n", fixedText.Text, "fixed text");
                Check.True(!CheckText(fixedText.Text).HasErrors, "the fixed lemma checks");
            }),
        ];
        foreach (var row in scenarios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await row.CheckCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_proof_file_may_hold_lemmas_and_plain_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckAt("sums.proof.agni", LemmaKit.SlowDouble + "lemma zero(n: Int)\n    requires n == 0\n    ensures slow_double(n) == 0\n{\n}\n"));
    }

    private static async Task A_proof_file_refuses_main_and_tests(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckAt("sums.proof.agni", Pos + "fn main() {\n    pos(1)\n}\n\ntest \"t\" {\n    pos(2)\n}\n");
        Check.Equal(2, file.AllDiagnostics.Count(static d => d.Code == DiagnosticCodes.ProofFileContent.Code), "main and the test are refused: " + Codes(file));
    }
}
