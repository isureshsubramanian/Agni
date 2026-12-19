using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.NamedProperties.PropertyKit;

namespace Agni.Tests.NamedProperties;

internal static class PropertyTextTests
{
    private const string ExpectedAnswers =
        "true false true false\ntrue false true false\ntrue true true\n[\"\", \"Zebra\", \"apple\", \"apple\", \"pear\", \"Äpfel\", \"\uFFFF\", \"\U0001F600\"]\n";

    private const string Sort = "ensures is_sorted(result) and same_items(result, values)";

    [Test(Smoke = true)]
    private static async Task Is_sorted_on_texts_uses_character_code_order_when_interpreted(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(await PropertyKit.SampleAsync("text", cancellationToken).ConfigureAwait(false), cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    [Test]
    private static async Task Is_sorted_on_texts_gives_the_same_answers_when_compiled(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f42-text");
        await kit.WriteAsync("names.agni", await PropertyKit.SampleAsync("text", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "names.agni").ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    [Test]
    private static async Task A_list_of_texts_is_accepted_and_reads_as_in_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn f(values: List<Text>) -> Bool {\n    return is_sorted(values)\n}\n"));
        ContractSheet sheet = SheetBuilder.Build(Parser.Parse(new SourceFile("f42.agni", "fn f(values: List<Text>) -> List<Text>\n    requires is_sorted(values)\n{\n    return values\n}\n")));
        Check.Equal("values is in order", sheet.Functions[0].Promises[0].Reading, "reading");
    }

    [Test(Smoke = true)]
    private static async Task A_sort_of_texts_stays_not_sure_and_is_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("text", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "sort_names", Sort);
        Check.True(!verdict.Proved && !verdict.IsBroken, "not sure, but it is " + (verdict.Proved ? "Proved" : "Broken"));
        Check.Contains(Limits.OtherItems, verdict.Reason);
    }

    [Test]
    private static async Task At_most_one_text_is_proved_in_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn one(a: Text) -> List<Text>\n    ensures is_sorted(result)\n{\n    return [a]\n}\n\n"
            + "fn none() -> List<Text>\n    ensures is_sorted(result)\n{\n    return []\n}\n",
            cancellationToken);
        IsProved(report, "one", "ensures is_sorted(result)");
        IsProved(report, "none", "ensures is_sorted(result)");
    }

    [Test(Smoke = true)]
    private static async Task A_misordered_sort_of_texts_is_broken_with_real_inputs(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("text-broken", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        IsBroken(report, "sort_names_backwards", Sort);
        IsBroken(report, "keep_names", "ensures is_sorted(result)");
        Check.Contains("values = [", ProvedKit.Promise(report, "sort_names_backwards", Sort).Counterexample!.Shown);
    }

    [Test]
    private static async Task A_broken_text_order_stops_the_program_at_run_time(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn keep(values: List<Text>) -> List<Text>\n    ensures is_sorted(result)\n{\n    return values\n}\n\nfn main() {\n    print(\"{keep([\"apple\", \"Zebra\"])}\")\n}\n",
            cancellationToken,
            path: "f42.agni").ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: keep broke its promise ensures is_sorted(result) at f42.agni:4:5");
    }

    [Test]
    private static async Task Lists_without_an_order_are_still_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn f(values: List<Bool>) -> Bool {\n    return is_sorted(values)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("Text (texts by character code", error.Message);
    }
}
