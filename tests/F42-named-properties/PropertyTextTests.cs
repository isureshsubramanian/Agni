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

    internal static async Task Is_sorted_on_texts_uses_character_code_order_when_interpreted(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(await PropertyKit.SampleAsync("text", cancellationToken).ConfigureAwait(false), cancellationToken, path: "f42.agni").ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(ExpectedAnswers, run.Output, "output");
    }

    internal static async Task A_broken_text_order_stops_the_program_at_run_time(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn keep(values: List<Text>) -> List<Text>\n    ensures is_sorted(result)\n{\n    return values\n}\n\nfn main() {\n    print(\"{keep([\"apple\", \"Zebra\"])}\")\n}\n",
            cancellationToken,
            path: "f42.agni").ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: keep broke its promise ensures is_sorted(result) at f42.agni:4:5");
    }

    internal static async Task Is_sorted_on_texts_gives_the_same_answers_when_compiled(CancellationToken cancellationToken)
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

    internal static async Task A_sort_of_texts_stays_not_sure_and_is_never_proved(CancellationToken cancellationToken)
    {
        VerificationReport report = await ReplayAsync(await PropertyKit.SampleAsync("text", cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "sort_names", Sort);
        Check.True(!verdict.Proved && !verdict.IsBroken, "not sure, but it is " + (verdict.Proved ? "Proved" : "Broken"));
        Check.True(!verdict.Reason.Contains(Limits.OtherItems, StringComparison.Ordinal), "text items are followed now, so the reason is not the item type: " + verdict.Reason);
    }

    [Test]
    private static async Task Texts_and_decimals_are_proved_in_order_by_their_own_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(
            "fn one(a: Text) -> List<Text>\n    ensures is_sorted(result)\n{\n    return [a]\n}\n\n"
            + "fn none() -> List<Text>\n    ensures is_sorted(result)\n{\n    return []\n}\n\n"
            + "fn pair(a: Text, b: Text) -> Bool\n    requires compare_text(a, b) <= 0\n    ensures is_sorted([a, b])\n{\n    return true\n}\n\n"
            + "fn any_pair(a: Text, b: Text) -> Bool\n    ensures is_sorted([a, b])\n{\n    return true\n}\n\n"
            + "fn first_word(ws: List<Text>) -> Text\n    requires ws.length > 0 and is_sorted(ws)\n    ensures forall w in ws: compare_text(result, w) <= 0\n{\n    return ws[0]\n}\n\n"
            + "fn same_back(a: List<Text>, b: List<Text>) -> Bool\n    requires same_items(a, b)\n    ensures same_items(b, a)\n{\n    return true\n}\n\n"
            + "fn equal_items(ws: List<Text>) -> Bool\n    requires ws.length > 1 and compare_text(ws[0], ws[1]) == 0\n    ensures ws[0] == ws[1]\n{\n    return true\n}\n\n"
            + "fn floats(a: Float, b: Float) -> Bool\n    requires a <= b\n    ensures is_sorted([a, b])\n{\n    return true\n}\n\n"
            + "fn one_float(x: Float) -> Bool\n    ensures is_sorted([x])\n{\n    return true\n}\n\n"
            + "fn non_nan(x: Float) -> Bool\n    requires not x.is_nan()\n    ensures is_sorted([x])\n{\n    return true\n}\n\n"
            + "fn nan_slice(x: Float) -> Bool\n    requires x.is_nan()\n    ensures not is_sorted([1.0, x][1..2])\n{\n    return true\n}\n\n"
            + "fn sorted_first(xs: List<Float>) -> Float\n    requires is_sorted(xs) and xs.length > 0\n    ensures not result.is_nan()\n{\n    return xs[0]\n}\n\n"
            + "fn maybe_nan(x: Float) -> Bool\n    ensures is_sorted([x, 1.0])\n{\n    return true\n}\n\n"
            + "fn same_floats(a: List<Float>, b: List<Float>) -> Bool\n    requires same_items(a, b)\n    ensures same_items(b, a)\n{\n    return true\n}\n\n"
            + "fn one_any<T: Ordered>(xs: List<T>) -> Bool\n    requires xs.length <= 1\n    ensures is_sorted(xs)\n{\n    return true\n}\n\n"
            + "fn sorted_floats(xs: List<Float>) -> List<Float>\n    ensures is_sorted(result)\n{\n    return sort(xs)\n}\n",
            cancellationToken);
        foreach ((string function, string promise, bool proved) in (ValueTuple<string, string, bool>[])
        [
            ("one", "ensures is_sorted(result)", true),
            ("none", "ensures is_sorted(result)", true),
            ("pair", "ensures is_sorted([a, b])", true),
            ("any_pair", "ensures is_sorted([a, b])", false),
            ("first_word", "ensures forall w in ws: compare_text(result, w) <= 0", true),
            ("same_back", "ensures same_items(b, a)", true),
            ("equal_items", "ensures ws[0] == ws[1]", true),
            ("floats", "ensures is_sorted([a, b])", true),
            ("one_float", "ensures is_sorted([x])", false),
            ("non_nan", "ensures is_sorted([x])", true),
            ("nan_slice", "ensures not is_sorted([1.0, x][1..2])", true),
            ("sorted_first", "ensures not result.is_nan()", true),
            ("maybe_nan", "ensures is_sorted([x, 1.0])", false),
            ("same_floats", "ensures same_items(b, a)", false),
            ("one_any", "ensures is_sorted(xs)", false),
            ("sorted_floats", "ensures is_sorted(result)", false),
        ])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (proved)
            {
                IsProved(report, function, promise);
            }
            else
            {
                Check.True(!ProvedKit.Promise(report, function, promise).Proved, function + " is never Proved");
            }
        }

        Check.Contains(Limits.OtherItems, ProvedKit.Promise(report, "same_floats", "ensures same_items(b, a)").Reason);
        Check.Contains(Limits.GenericProperty, ProvedKit.Promise(report, "one_any", "ensures is_sorted(xs)").Reason);
        Check.Contains(Limits.Sorted, ProvedKit.Promise(report, "sorted_floats", "ensures is_sorted(result)").Reason);
        ProvedKit.EveryProofPassesTheKernel(report);
    }

    internal static async Task Lists_without_an_order_are_still_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith("fn f(values: List<Bool>) -> Bool {\n    return is_sorted(values)\n}\n", DiagnosticCodes.TypeMismatch);
        Check.Contains("Text (texts by character code", error.Message);
    }
}
