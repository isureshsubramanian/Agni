using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.AgentKit;

internal static class AgentKitTests
{
    [Test(Smoke = true)]
    private static Task Example_hello_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("hello", cancellationToken);

    [Test]
    private static Task Example_greeting_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("greeting", cancellationToken);

    [Test]
    private static Task Example_fizz_buzz_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("fizz_buzz", cancellationToken);

    [Test]
    private static Task Example_factorial_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("factorial", cancellationToken);

    [Test]
    private static Task Example_gcd_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("gcd", cancellationToken);

    [Test]
    private static Task Example_primes_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("primes", cancellationToken);

    [Test(Smoke = true)]
    private static Task Example_temperature_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("temperature", cancellationToken);

    [Test]
    private static Task Example_bits_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("bits", cancellationToken);

    [Test]
    private static Task Example_grades_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("grades", cancellationToken);

    [Test]
    private static Task Example_collatz_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("collatz", cancellationToken);

    [Test]
    private static Task Example_ignore_result_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("ignore_result", cancellationToken);

    [Test]
    private static Task Example_maths_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("maths", cancellationToken);

    [Test]
    private static Task Example_lookup_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("lookup", cancellationToken);

    [Test]
    private static Task Example_exit_code_gives_its_recorded_exit_code(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("exit_code", cancellationToken);

    [Test]
    private static Task Example_ownership_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("ownership", cancellationToken);

    [Test]
    private static Task Example_waiting_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("waiting", cancellationToken);

    [Test]
    private static Task Example_shopping_runs_and_matches_its_output(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("shopping", cancellationToken);

    [Test]
    private static Task Example_stopped_stops_with_the_assert_message_and_70(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("stopped", cancellationToken);

    [Test]
    private static Task Example_promises_keeps_two_promises_then_stops_on_a_broken_requires(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("promises", cancellationToken);

    [Test]
    private static Task Example_quantities_converts_outside_text_into_a_range_type(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("quantities", cancellationToken);

    [Test]
    private static Task Example_largest_keeps_its_loop_promises(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("largest", cancellationToken);

    [Test]
    private static Task Example_sum_to_runs_a_function_that_calls_itself(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("sum_to", cancellationToken);

    [Test]
    private static Task Example_doubling_ignores_its_lemma_and_calc_when_run(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("doubling", cancellationToken);

    [Test]
    private static async Task Example_doubling_proves_the_fast_version_equals_the_slow_one(CancellationToken cancellationToken)
    {
        ProcessResult result = await KitFiles.AgniAsync(KitFiles.ExampleNamed("doubling"), cancellationToken, "verify").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "agni verify exit code; " + result.Output + result.Error);
        Check.Contains("Proved    same_double  ensures slow_double(n) == n * 2", result.Output);
        Check.Contains("Proved    fast_double  ensures result == slow_double(n)", result.Output);
        Check.Contains("3 of 3 proof steps proved", result.Output);
    }

    [Test]
    private static Task Example_sum_list_adds_up_a_list_and_pays_through_a_mut_parameter(CancellationToken cancellationToken) =>
        KitFiles.RunMatchesRecordingAsync("sum_list", cancellationToken);

    [Test]
    private static async Task Example_sum_list_proves_every_promise_and_every_arithmetic_check(CancellationToken cancellationToken)
    {
        ProcessResult result = await KitFiles.AgniAsync(KitFiles.ExampleNamed("sum_list"), cancellationToken, "verify").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "agni verify exit code; " + result.Output + result.Error);
        Check.Contains("6 of 6 promises proved; 3 of 3 arithmetic checks proved.", result.Output);
        string[] proved =
        [
            "Proved    total  requires forall p in prices: p >= 0 and p <= 100000",
            "Proved    total  ensures result >= 0 and result <= 100000 * prices.length",
            "Proved    total  invariant sum >= 0 and sum <= 100000 * i",
            "Proved    total  decreases prices.length - i",
            "Proved    pay  ensures account.balance == old(account.balance) - fee",
            "Proved    Account.withdraw  requires amount > 0 and amount <= balance",
            "Proved    Account.withdraw  ensures balance == old(balance) - amount",
        ];
        foreach (string line in proved)
        {
            Check.Contains(line, result.Output);
        }
    }

    [Test(Smoke = true)]
    private static async Task Every_example_is_checked_by_a_run_test_and_has_a_recording(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string[] covered =
        [
            "bits", "collatz", "doubling", "exit_code", "factorial", "fizz_buzz", "gcd", "grades", "greeting", "hello",
            "ignore_result", "largest", "lookup", "maths", "ownership", "primes", "promises", "quantities", "shopping", "stopped", "sum_list", "sum_to", "temperature", "waiting",
        ];
        Check.SameItems(covered, KitFiles.Examples().Select(e => e.Name), "examples with a run test");
        foreach (Example example in KitFiles.Examples())
        {
            Check.True(File.Exists(Path.Combine(example.Folder, example.Name + ".out")), $"{example.FileName} has a recorded .out file");
        }
    }

    [Test(Smoke = true)]
    private static async Task Agni_test_passes_on_every_example_with_tests(CancellationToken cancellationToken)
    {
        Example[] withTests = [.. KitFiles.Examples().Where(e => e.HasTests)];
        Check.True(withTests.Length >= 5, $"several examples carry tests; found {withTests.Length}");
        foreach (Example example in withTests)
        {
            ProcessResult result = await KitFiles.AgniAsync(example, cancellationToken, "test").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, $"{example.FileName}: agni test exit code; {result.Output}{result.Error}");
            Check.Contains(" 0 failed", result.Output);
        }
    }

    [Test]
    private static async Task Every_example_is_in_the_standard_layout(CancellationToken cancellationToken)
    {
        foreach (Example example in KitFiles.Examples())
        {
            ProcessResult result = await KitFiles.AgniAsync(example, cancellationToken, "fmt", "--check").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, $"{example.FileName}: agni fmt --check; {result.Error}");
        }
    }

    [Test(Smoke = true)]
    private static async Task The_skill_file_names_every_example(CancellationToken cancellationToken)
    {
        string skill = await KitFiles.ReadTextAsync(KitFiles.SkillPath, cancellationToken).ConfigureAwait(false);
        foreach (Example example in KitFiles.Examples())
        {
            Check.Contains(example.FileName, skill);
        }
    }

    [Test(Smoke = true)]
    private static async Task The_grammar_is_well_formed_and_reserves_the_compiler_words(CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(KitFiles.GrammarPath, cancellationToken).ConfigureAwait(false);
        EbnfGrammar grammar = EbnfGrammar.Parse(text);
        Ebnf reserved = grammar.Rules["RESERVED"];
        string[] words = reserved is EbnfChoice choice
            ? [.. choice.Options.OfType<EbnfLiteral>().Select(l => l.Text)]
            : [];
        Check.SameItems([.. TokenFacts.ReservedWords, .. TokenFacts.BuiltInNames], words, "reserved words in the grammar");
    }

    [Test(Smoke = true)]
    private static async Task The_grammar_accepts_every_example(CancellationToken cancellationToken)
    {
        GrammarReader reader = KitFiles.Grammar();
        foreach (Example example in KitFiles.Examples())
        {
            string text = await File.ReadAllTextAsync(example.SourcePath, cancellationToken).ConfigureAwait(false);
            GrammarVerdict verdict = reader.Read(text);
            Check.True(verdict.Accepted, $"{example.FileName}: {verdict.Reason}");
        }
    }

    [Test]
    private static async Task The_grammar_accepts_every_accept_sample(CancellationToken cancellationToken)
    {
        GrammarReader reader = KitFiles.Grammar();
        IReadOnlyList<string> samples = KitFiles.Samples("accept");
        Check.True(samples.Count >= 8, $"there are accept samples; found {samples.Count}");
        foreach (string path in samples)
        {
            string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            GrammarVerdict verdict = reader.Read(text);
            Check.True(verdict.Accepted, $"{Path.GetFileName(path)}: {verdict.Reason}");
        }
    }

    [Test]
    private static async Task The_grammar_refuses_every_refuse_sample(CancellationToken cancellationToken)
    {
        GrammarReader reader = KitFiles.Grammar();
        IReadOnlyList<string> samples = KitFiles.Samples("refuse");
        Check.True(samples.Count >= 12, $"there are refuse samples; found {samples.Count}");
        foreach (string path in samples)
        {
            string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            Check.True(!reader.Read(text).Accepted, $"{Path.GetFileName(path)} should be refused by the grammar");
        }
    }

    [Test]
    private static async Task The_parser_reads_every_accept_sample_without_a_diagnostic(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string path in KitFiles.Samples("accept"))
        {
            IReadOnlyList<Diagnostic> diagnostics = KitFiles.ParserDiagnostics(path);
            Check.Equal(0, diagnostics.Count, $"{Path.GetFileName(path)}: {string.Join(" ", diagnostics.Select(d => d.Code + " " + d.Message))}");
        }
    }

    [Test]
    private static async Task The_compiler_refuses_every_refuse_sample_with_an_error_code(CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (string path in KitFiles.Samples("refuse"))
        {
            IReadOnlyList<Diagnostic> errors = KitFiles.CompilerErrors(path);
            Check.True(errors.Count > 0, $"{Path.GetFileName(path)} should be refused by the compiler");
            Check.True(errors.All(e => DiagnosticCodes.Find(e.Code) is not null), $"{Path.GetFileName(path)}: every error has a documented code");
        }
    }

    [Test(Smoke = true)]
    private static async Task The_compiler_and_the_grammar_agree_on_every_sample_and_example(CancellationToken cancellationToken)
    {
        GrammarReader reader = KitFiles.Grammar();
        string[] files =
        [
            .. KitFiles.Samples("accept"),
            .. KitFiles.Samples("refuse"),
            .. KitFiles.Examples().Select(e => e.SourcePath),
        ];
        var disagreements = new List<string>();
        foreach (string path in files)
        {
            string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            bool grammarAccepts = reader.Read(text).Accepted;
            bool compilerAccepts = KitFiles.CompilerErrors(path).Count == 0;
            if (grammarAccepts != compilerAccepts)
            {
                disagreements.Add($"{Path.GetFileName(path)} (grammar {(grammarAccepts ? "accepts" : "refuses")}, compiler {(compilerAccepts ? "accepts" : "refuses")})");
            }
        }

        Check.SameItems([], disagreements, "files where the grammar and the compiler disagree");
    }

    [Test]
    private static async Task The_grammar_line_rule_joins_lines_only_where_the_language_does(CancellationToken cancellationToken)
    {
        await Task.Yield();
        GrammarReader reader = KitFiles.Grammar();
        string afterOperator = "fn main() {\n    let a = 1 +\n        2\n    print(\"{a}\")\n}\n";
        string insideBrackets = "fn f(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn main() {\n    let x = f(\n        1,\n        2,\n    )\n    print(\"{x}\")\n}\n";
        string beforeElse = "fn main() {\n    if true {\n        print(\"a\")\n    }\n    else {\n        print(\"b\")\n    }\n}\n";
        string brokenBeforeOperator = "fn main() {\n    let a = 1\n        + 2\n}\n";
        string twoOnOneLine = "fn main() {\n    let a = 1 let b = 2\n}\n";
        Check.True(reader.Read(afterOperator).Accepted, "a line that ends with + goes on");
        Check.True(reader.Read(insideBrackets).Accepted, "line breaks inside ( ) do not end the statement");
        Check.True(reader.Read(beforeElse).Accepted, "a line that starts with else continues the line before");
        Check.True(!reader.Read(brokenBeforeOperator).Accepted, "a line that starts with + is a new statement, and + 2 is not a statement");
        Check.True(!reader.Read(twoOnOneLine).Accepted, "two statements on one line");
        Check.True(!reader.Read("fn main() {\n    print(\"a\\qb\")\n}\n").Accepted, "an unknown escape cannot be cut into a token");
    }
}
