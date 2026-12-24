using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Examples;

internal static class ExampleCliTests
{
    private const string Shop = "examples-shop.agni";

    private const string Weak = "examples-weak.agni";

    [Test(Smoke = true)]
    private static async Task Examples_are_listed_with_ids_and_nothing_is_changed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-list");
        string before = await CopySampleAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--examples").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "listed: " + result.Error);
        Check.Contains("Examples for examples-shop.agni (seed 1). Answer with --answer id=yes or id=no, separated by commas.\n", result.Output);
        Check.Contains("total_cents  (requires quantity >= 0 and quantity <= 100; requires price >= 0 and price <= 10000; ensures result == quantity * price)\n", result.Output);
        Check.Contains(("  ASK         " + (await FullIdAsync(kit, Shop, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "  quantity = "), result.Output);
        Check.Contains(": correct?\n", result.Output);
        Check.Contains("Result: 12 examples, 0 approved, 0 flagged, 12 waiting for an answer; 0 approved examples failing", result.Output);
        Check.Equal(before, await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false), "listing changes nothing");
    }

    [Test(Smoke = true)]
    private static async Task Yes_answers_save_each_example_once(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("imported constructors", Approve_imported_constructors),
            ("save and run", A_yes_is_saved_as_a_permanent_test_that_agni_test_runs),
            ("repeat approval", An_approved_example_is_shown_as_approved_and_never_saved_twice),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Approve_imported_constructors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-imported");
        await kit.WriteAsync("data.agni", "pub record Box { n: Int }\npub choice Pick { A(box: Box), B }\n",
            cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", "use data\nfn f(x: data.Box) -> data.Pick\n    ensures true\n{ return data.A(box: x) }\n",
            cancellationToken).ConfigureAwait(false);
        string id = await FullIdAsync(kit, "app.agni", "f-1", cancellationToken).ConfigureAwait(false);
        ProcessResult saved = await kit.AgniAsync(cancellationToken, "contracts", "app.agni", "--answer", id + "=yes").ConfigureAwait(false);
        Check.Contains("SAVED", saved.Output);
        ProcessResult tested = await kit.AgniAsync(cancellationToken, "test", "app.agni").ConfigureAwait(false);
        Check.Equal(0, tested.ExitCode, tested.Output + tested.Error);
        Check.Contains("PASS  f approved example 1", tested.Output);
    }

    private static async Task A_yes_is_saved_as_a_permanent_test_that_agni_test_runs(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-yes");
        string before = await CopySampleAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", ((await FullIdAsync(kit, Shop, "total_cents-2", cancellationToken).ConfigureAwait(false)) + "=yes," + (await FullIdAsync(kit, Shop, "step_right-1", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "answers that agree: " + result.Error + result.Output);
        Check.Contains(("  SAVED       " + (await FullIdAsync(kit, Shop, "total_cents-2", cancellationToken).ConfigureAwait(false)) + "  quantity = "), result.Output);
        Check.Contains("      saved as the test \"total_cents approved example 1\" at the end of examples-shop.agni; 'agni test' repeats it\n", result.Output);
        Check.Contains("saved as the test \"step_right approved example 1\"", result.Output);
        string after = await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        Check.True(after.StartsWith(before.TrimEnd('\n'), StringComparison.Ordinal), "the file is only added to");
        Check.Contains("\n\ntest \"total_cents approved example 1\" {\n    assert total_cents(", after);
        Check.Contains("\n\ntest \"step_right approved example 1\" {\n    assert step_right(Point(x: ", after);

        ProcessResult tests = await kit.AgniAsync(cancellationToken, "test", Shop).ConfigureAwait(false);
        Check.Equal(0, tests.ExitCode, "the saved examples pass: " + tests.Output);
        Check.Contains("PASS  total_cents approved example 1", tests.Output);
        Check.Contains("PASS  step_right approved example 1", tests.Output);
    }

    private static async Task An_approved_example_is_shown_as_approved_and_never_saved_twice(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-twice");
        await CopySampleAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", ((await FullIdAsync(kit, Shop, "half-3", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        string once = await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult again = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", ((await FullIdAsync(kit, Shop, "half-3", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        Check.Equal(0, again.ExitCode, "still agrees");
        Check.Equal(once, await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false), "not saved twice");
        ProcessResult listed = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--examples").ConfigureAwait(false);
        Check.Contains(("  APPROVED    " + (await FullIdAsync(kit, Shop, "half-3", cancellationToken).ConfigureAwait(false)) + "  n = "), listed.Output);
        Check.Contains(" (approved, saved as a test)\n", listed.Output);
        Check.Contains("Result: 12 examples, 1 approved, 0 flagged, 11 waiting for an answer;", listed.Output);
    }

    [Test(Smoke = true)]
    private static async Task No_answers_flag_cases_and_preserve_other_saved_tests(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("flag contents", A_no_is_flagged_with_the_case_and_the_promise_shown),
            ("mixed answers", Agreeing_and_disagreeing_answers_together_save_the_yes_and_flag_the_no),
            ("previous approval", A_no_on_an_approved_example_retires_only_its_test),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_no_is_flagged_with_the_case_and_the_promise_shown(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-no");
        string before = await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        ProcessResult listed = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--examples").ConfigureAwait(false);
        Check.Contains(("  ASK         " + (await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "  quantity = 2, price = 3 gives 5: correct?\n"), listed.Output);

        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", ((await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "=no")).ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "a disagreeing answer fails the command");
        Check.Contains(
            ("  FLAGGED     " + (await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "  quantity = 2, price = 3 gives 5\n")
            + "      You answered no, but the code gives 5 and its promise 'ensures result >= 0' allows it, so your answer and the promise disagree.\n"
            + "      Either the promise is too weak to rule out this result (then correct the promise so it does, and the code with it), or the answer is mistaken.\n",
            result.Output);
        Check.Contains("Result: 3 examples, 0 approved, 1 flagged, 2 waiting for an answer;", result.Output);
        Check.Equal(before, await ReadAsync(kit, Weak, cancellationToken).ConfigureAwait(false), "a no saves nothing");
    }

    private static async Task Agreeing_and_disagreeing_answers_together_save_the_yes_and_flag_the_no(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-mixed");
        await CopySampleAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", ((await FullIdAsync(kit, Shop, "greet-1", cancellationToken).ConfigureAwait(false)) + "=no, " + (await FullIdAsync(kit, Shop, "half-1", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "one answer disagrees");
        Check.Contains(("  FLAGGED     " + (await FullIdAsync(kit, Shop, "greet-1", cancellationToken).ConfigureAwait(false)) + "  name = \"\" gives \"hi \"\n"), result.Output);
        Check.Contains("its promise 'ensures result != \"\"' allows it", result.Output);
        Check.Contains(("  SAVED       " + (await FullIdAsync(kit, Shop, "half-1", cancellationToken).ConfigureAwait(false)) + "  n = "), result.Output);
        Check.Contains("test \"half approved example 1\"", await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false));
    }

    private static async Task A_no_on_an_approved_example_retires_only_its_test(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-change-mind");
        await CopySampleAsync(kit, Shop, cancellationToken).ConfigureAwait(false);
        string otherId = await FullIdAsync(kit, Shop, "half-1", cancellationToken).ConfigureAwait(false);
        ProcessResult other = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", otherId + "=yes").ConfigureAwait(false);
        Check.Equal(0, other.ExitCode, other.Error + other.Output);
        string before = await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false);

        string id = await FullIdAsync(kit, Shop, "total_cents-3", cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", id + "=yes").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Error + approved.Output);
        Check.Contains("test \"total_cents approved example 1\"", await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false));

        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Shop, "--answer", id + "=no").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "flagged");
        Check.Contains("  FLAGGED     " + id, result.Output);
        Check.Contains("its promise 'ensures result == quantity * price' allows it", result.Output);
        Check.Equal(before.TrimEnd(), (await ReadAsync(kit, Shop, cancellationToken).ConfigureAwait(false)).TrimEnd(),
            "only the reversed example's test is removed");
        using var baseline = JsonDocument.Parse(await ReadAsync(kit, Path.ChangeExtension(Shop, ".baseline.json"), cancellationToken).ConfigureAwait(false));
        Check.SameItems(["half approved example 1"], baseline.RootElement.GetProperty("approvedExamples").EnumerateObject().Select(static item => item.Name));
        Check.Equal(1, baseline.RootElement.GetProperty("rejectedExamples").GetArrayLength());
        Check.Equal("total_cents", baseline.RootElement.GetProperty("rejectedExamples")[0].GetProperty("function").GetString());
    }

    [Test(Smoke = true)]
    private static async Task Broken_locked_examples_are_reported(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("text and test exit", A_locked_example_that_later_fails_is_reported_and_fails_agni_test),
            ("JSON", A_locked_example_is_reported_in_json),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_locked_example_that_later_fails_is_reported_and_fails_agni_test(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-locked");
        await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", ((await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        string approved = await ReadAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        Check.Contains("    assert total_cents(2, 3) == 5\n", approved);

        await kit.WriteAsync(Weak, approved.Replace("return quantity + price", "return quantity * price", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--examples").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "a failing approved example fails the command");
        Check.Contains("FAILING     the approved example \"total_cents approved example 1\" (examples-weak.agni:10) no longer holds\n", result.Output);
        Check.Contains("      Agni stopped the program: assert failed in total_cents(2, 3) == 5 at examples-weak.agni:11:5\n", result.Output);
        Check.Contains("      A person approved this result. Put the code back so it gives the approved result, or ask a person to review the change.\n", result.Output);
        Check.True(!result.Output.Contains("quantity = 2, price = 3 gives", StringComparison.Ordinal), "an input with an approved example is not asked again: " + result.Output);
        Check.Contains("; 1 approved example failing", result.Output);

        ProcessResult tests = await kit.AgniAsync(cancellationToken, "test", Weak).ConfigureAwait(false);
        Check.Equal(1, tests.ExitCode, "agni test fails too");
        Check.Contains("FAIL  total_cents approved example 1", tests.Output);
    }

    private static async Task A_locked_example_is_reported_in_json(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-locked-json");
        await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", ((await FullIdAsync(kit, Weak, "total_cents-2", cancellationToken).ConfigureAwait(false)) + "=yes")).ConfigureAwait(false);
        string approved = await ReadAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Weak, approved.Replace("return quantity + price", "return quantity + price + 1", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--examples", "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "fails");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("flagged", root.GetProperty("status").GetString(), "status");
        JsonElement failing = root.GetProperty("failingExamples")[0];
        Check.Equal("total_cents approved example 1", failing.GetProperty("test").GetString(), "test");
        Check.Equal(10, failing.GetProperty("line").GetInt32(), "line");
        Check.Contains("assert failed", failing.GetProperty("message").GetString() ?? string.Empty);
    }

    [Test]
    private static async Task The_json_lists_every_case_with_its_state(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-json");
        await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", ((await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "=no," + (await FullIdAsync(kit, Weak, "total_cents-2", cancellationToken).ConfigureAwait(false)) + "=yes"), "--json").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "one flagged");
        Check.Equal(string.Empty, result.Error, "nothing on standard error");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("contracts", root.GetProperty("command").GetString(), "command");
        Check.True(root.GetProperty("examples").GetBoolean(), "examples");
        Check.Equal(1L, root.GetProperty("seed").GetInt64(), "seed");
        JsonElement cases = root.GetProperty("functions")[0].GetProperty("cases");
        Check.Equal(((await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false))), cases[0].GetProperty("id").GetString(), "id");
        Check.Equal("flagged", cases[0].GetProperty("state").GetString(), "the no");
        Check.Equal("5", cases[0].GetProperty("result").GetString(), "result");
        Check.Equal("quantity", cases[0].GetProperty("inputs")[0].GetProperty("name").GetString(), "input name");
        Check.Contains("your answer and the promise disagree", cases[0].GetProperty("message").GetString() ?? string.Empty);
        Check.Equal("saved", cases[1].GetProperty("state").GetString(), "the yes");
        Check.Equal("total_cents approved example 1", cases[1].GetProperty("savedTest").GetString(), "saved test");
        Check.Equal("asked", cases[2].GetProperty("state").GetString(), "not answered");
    }

    [Test]
    private static async Task Invalid_answers_are_usage_errors(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("unoffered example", An_answer_for_an_example_that_is_not_offered_is_a_usage_error),
            ("invalid answer", An_answer_that_is_not_yes_or_no_is_a_usage_error),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task An_answer_for_an_example_that_is_not_offered_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-unknown");
        string before = await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", ((await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + "=yes,total_cents-9-0000=yes")).ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, "usage error");
        Check.Contains(("--answer names the example total_cents-9-0000 that this file does not offer. The examples offered are " + (await FullIdAsync(kit, Weak, "total_cents-1", cancellationToken).ConfigureAwait(false)) + ", " + (await FullIdAsync(kit, Weak, "total_cents-2", cancellationToken).ConfigureAwait(false)) + ", " + (await FullIdAsync(kit, Weak, "total_cents-3", cancellationToken).ConfigureAwait(false)) + "."), result.Error);
        Check.Equal(before, await ReadAsync(kit, Weak, cancellationToken).ConfigureAwait(false), "nothing saved when one answer is wrong");
    }

    private static async Task An_answer_that_is_not_yes_or_no_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-badword");
        await CopySampleAsync(kit, Weak, cancellationToken).ConfigureAwait(false);
        ProcessResult maybe = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", "total_cents-1=maybe").ConfigureAwait(false);
        Check.Equal(2, maybe.ExitCode, "usage error");
        Check.Contains("--answer needs answers written as id=yes or id=no, separated by commas, as in --answer total-1-a3f9=yes,total-2-b421=no, but 'total_cents-1=maybe' was given.", maybe.Error);
        ProcessResult twice = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--answer", "total_cents-1-0000=yes,total_cents-1-0000=no").ConfigureAwait(false);
        Check.Equal(2, twice.ExitCode, "usage error");
        Check.Contains("--answer answers total_cents-1-0000 twice", twice.Error);
    }

    [Test]
    private static async Task Contracts_explains_when_examples_are_unavailable(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("missing intent", A_file_with_a_missing_intent_line_shows_no_examples),
            ("unsupported function", Functions_without_examples_say_why),
        ];
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task A_file_with_a_missing_intent_line_shows_no_examples(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-refused");
        string text = await File.ReadAllTextAsync(SamplePath(Weak), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Weak, text[(text.IndexOf('\n', StringComparison.Ordinal) + 1)..], cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Weak, "--examples").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "refused");
        Check.Contains("examples-weak.agni:1:8: error AGNI3080", result.Error);
        Check.Contains("examples-weak.agni: 1 error. No examples are shown until the file has no errors.", result.Error);
        Check.Equal(string.Empty, result.Output, "no examples");
    }

    private static async Task Functions_without_examples_say_why(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-none");
        await CopySampleAsync(kit, "examples-none.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", "examples-none.agni", "--examples").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "nothing to answer is not a failure");
        Check.Contains(("  ASK         " + (await FullIdAsync(kit, "examples-none.agni", "names-2", cancellationToken).ConfigureAwait(false)) + "  n = 0 gives []: correct?\n"), result.Output);
        Check.Contains("NO EXAMPLES bump: it changes a value it is given", result.Output);
        Check.Contains("Result: 3 examples, 0 approved, 0 flagged, 3 waiting for an answer; 0 approved examples failing", result.Output);
    }

    [Test]
    private static async Task The_help_of_contracts_explains_examples(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-help");
        ProcessResult help = await kit.AgniAsync(cancellationToken, "contracts", "--help").ConfigureAwait(false);
        Check.Equal(0, help.ExitCode, "help");
        Check.Contains("--examples", help.Output);
        Check.Contains("--answer <full-id=yes|no,...>", help.Output);
        Check.Contains("--answer total-1-a3f9=yes,total-2-b421=no", help.Output);
        Check.Contains("A yes is saved as an ordinary test at the end of the file", help.Output);
    }
}
