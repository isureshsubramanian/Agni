using System.Diagnostics;
using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Records;

internal static class ReviewF09FoundTests
{
    private static Task<string> ReviewSampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F09-records", "Samples", "review-" + name + ".agni"), cancellationToken);

    [Test(FullGate = true)]
    private static Task Value_match_handles_leaving_arms_and_unused_results(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("all arms leave", Review_a_value_match_whose_arms_all_leave_is_refused_instead_of_crashing),
                ("print arm has no used result", Review_a_final_match_arm_that_prints_is_not_called_a_used_result),
            ], cancellationToken);

    private static async Task Review_a_value_match_whose_arms_all_leave_is_refused_instead_of_crashing(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("arms-all-leave", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.Equal("AGNI2022,AGNI2022", Codes(file), "both value matches whose arms all leave are refused");
        Check.True(file.AllDiagnostics.All(d => d.Message.Contains("can never give a value", StringComparison.Ordinal)), "the message says why: " + Codes(file));
    }

    [Test(FullGate = true)]
    private static Task Record_field_declarations_are_validated(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nothing field", Review_a_field_of_type_nothing_is_refused_by_the_checker),
                ("reserved field name", Review_a_field_named_print_is_refused_like_a_let_named_print),
            ], cancellationToken);

    private static async Task Review_a_field_of_type_nothing_is_refused_by_the_checker(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("nothing-field", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.True(file.HasErrors, "a field of type Nothing must be refused before 'agni build' crashes on it");
    }

    [Test(FullGate = true)]
    private static Task Record_and_choice_bodies_follow_standard_syntax(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("stray commas", Review_stray_commas_in_record_and_choice_bodies_are_errors),
                ("standard layout", Review_record_and_choice_bodies_have_one_standard_layout),
            ], cancellationToken);

    private static async Task Review_stray_commas_in_record_and_choice_bodies_are_errors(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("stray-commas", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.True(file.HasErrors, "doubled and leading commas are not a list form: " + Codes(file));
    }

    private static async Task Review_record_and_choice_bodies_have_one_standard_layout(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string plainChoice = Format("choice Light {\n    Red\n    Green\n}\n");
        Check.Equal(plainChoice, Format("choice Light {\n    Red,\n    Green\n}\n"), "a comma after one case only");
        Check.Equal(plainChoice, Format("choice Light {\n    Red,\n    Green,\n}\n"), "a comma after every case");
        string plainRecord = Format("record Point {\n    x: Int\n    y: Int\n}\n");
        Check.Equal(plainRecord, Format("record Point {\n    x: Int,\n    y: Int,\n}\n"), "a comma after every field");
        Check.Equal(plainRecord, Format("record Point { x: Int, y: Int }\n"), "fields written on one line");
    }

    [Test(FullGate = true)]
    private static Task Choice_validation_handles_large_and_conflicting_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("every-case complexity", Review_the_every_case_check_does_not_take_exponential_time),
                ("case named like choice", Review_a_case_named_like_its_choice_gives_no_contradicting_follow_on_errors),
            ], cancellationToken);

    private static async Task Review_the_every_case_check_does_not_take_exponential_time(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const int count = 24;
        var text = new StringBuilder("record Flags {\n");
        for (int i = 0; i < count; i++)
        {
            text.Append("    f").Append(i).Append(": Bool\n");
        }

        text.Append("}\n\nfn pick(r: Flags) -> Int {\n    return match r {\n");
        for (int i = 0; i < count; i++)
        {
            string[] patterns = [.. Enumerable.Repeat("_", count)];
            patterns[i] = "true";
            text.Append("        Flags(").Append(string.Join(", ", patterns)).Append(") => ").Append(i).Append('\n');
        }

        text.Append("        Flags(").Append(string.Join(", ", Enumerable.Repeat("false", count))).Append(") => 99\n    }\n}\n\nfn main() {}\n");
        var clock = Stopwatch.StartNew();
        CheckedFile file = CheckText(text.ToString());
        clock.Stop();
        Accepted(file);
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(3), "checking a 25-arm match took " + clock.Elapsed.TotalSeconds + " s");
    }

    private static async Task Review_a_field_named_print_is_refused_like_a_let_named_print(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("field-hides-print", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        string codes = Codes(file);
        Check.True(codes.Contains("AGNI2004", StringComparison.Ordinal), "the field name is refused: " + codes);
        Check.True(!codes.Contains("AGNI2010", StringComparison.Ordinal), "print(\"inside\") still means the built-in: " + codes);
    }

    private static async Task Review_a_final_match_arm_that_prints_is_not_called_a_used_result(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("final-match-print-arm", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.Equal("AGNI2011", Codes(file), "only the missing return is reported");
    }

    [Test(FullGate = true)]
    private static async Task Review_changing_a_field_of_a_call_result_gives_one_error(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("follow-on", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.Equal(1, file.AllDiagnostics.Count(), "one mistake, one error: " + Codes(file));
    }

    private static async Task Review_a_case_named_like_its_choice_gives_no_contradicting_follow_on_errors(CancellationToken cancellationToken)
    {
        string source = await ReviewSampleAsync("case-clash", cancellationToken).ConfigureAwait(false);
        CheckedFile file = CheckText(source);
        Check.Equal("AGNI2102", Codes(file), "only the name clash is reported");
    }
}
