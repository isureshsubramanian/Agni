using Agni.Diagnostics;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Examples;

internal static class IntentLineTests
{
    private const string Total = "pub fn total_cents(quantity: Int, price: Int) -> Int {\n    return quantity * price\n}\n";

    [Test(Smoke = true)]
    private static async Task A_public_function_without_an_intent_line_is_rejected_at_its_name(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic missing = OnlyIntentError(Total);
        Check.Equal(Severity.Error, missing.Severity);
        Check.Equal("total_cents", Underlined(missing), "the name is underlined");
        Check.Equal(
            "The public function total_cents has no intent line: there is no comment directly above it. Write one plain sentence on the line directly above it, as a comment starting with " + Note + ", saying what total_cents is for.",
            missing.Message,
            "message");
        Check.Equal(0, missing.Fixes.Count, "no tool can know what the function is for, so no fix is offered");
    }

    [Test]
    private static async Task Public_with_intent_and_private_functions_are_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source)[] rows =
        [
            ("public with intent", Intent("Works out the total price in cents.") + Total),
            ("private", Total["pub ".Length..]),
        ];
        foreach (var (label, source) in rows)
        {
            try
            {
                Accepted(source);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Misplaced_or_empty_intent_lines_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Message, int? Line)[] rows =
        [
            ("empty", Note + "   \n" + Total, "has no intent line: the comment directly above it is empty.", null),
            ("blank line between", Intent("Works out the total price in cents.") + "\n" + Total, "has no intent line: a blank line separates it from the comment above.", 3),
            ("code between", Intent("Gives one.") + "fn one() -> Int {\n    return 1\n}\n" + Total, "there is no comment directly above it", null),
        ];
        foreach (var (label, source, message, line) in rows)
        {
            try
            {
                Diagnostic missing = OnlyIntentError(source);
                Check.Contains(message, missing.Message);
                if (line is int expectedLine)
                {
                    Check.Equal(expectedLine, missing.Location.File.GetLine(missing.Location.Span.Start), "reported on the function's own line");
                }
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task A_public_function_inside_a_record_needs_an_intent_line_too(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string record = "record Cart {\n    items: Int\n\n    pub fn count() -> Int {\n        return items\n    }\n}\n";
        Diagnostic missing = OnlyIntentError(record);
        Check.Contains("The public function Cart.count has no intent line", missing.Message);
        Check.Equal("count", Underlined(missing), "the name is underlined");
        Accepted(record.Replace("    pub fn", "    " + Intent("Counts the items in the cart.") + "    pub fn", StringComparison.Ordinal));
    }

    [Test]
    private static async Task Each_public_function_without_an_intent_line_is_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = Total + "\npub fn tax_cents(total: Int) -> Int {\n    return total / 10\n}\n\n" + Intent("Adds the tax.") + "pub fn with_tax(total: Int) -> Int {\n    return total + tax_cents(total)\n}\n";
        Diagnostic[] missing = IntentErrors(text);
        Check.Equal("total_cents,tax_cents", string.Join(",", missing.Select(Underlined)), "the two without an intent line");
    }

    [Test]
    private static async Task Check_and_run_refuse_a_public_function_without_an_intent_line(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-intent");
        await kit.WriteAsync("shop.agni", Total + "\nfn main() {\n    print(\"{total_cents(3, 250)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult check = await kit.AgniAsync(cancellationToken, "check", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, check.ExitCode, "check refuses");
        Check.Contains("shop.agni:1:8: error AGNI3080: The public function total_cents has no intent line", check.Error);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, run.ExitCode, "run refuses");
        Check.Equal(string.Empty, run.Output, "nothing ran");

        await kit.WriteAsync("shop.agni", Intent("Works out the total price in cents.") + Total + "\nfn main() {\n    print(\"{total_cents(3, 250)}\")\n}\n", cancellationToken)
            .ConfigureAwait(false);
        ProcessResult fixedRun = await kit.AgniAsync(cancellationToken, "run", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, fixedRun.ExitCode, "runs once the intent line is written: " + fixedRun.Error);
        Check.Equal("750\n", fixedRun.Output, "output");
    }

    [Test]
    private static async Task The_intent_line_is_shown_on_the_contract_sheet(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f40-sheet");
        await CopySampleAsync(kit, "examples-shop.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", "examples-shop.agni").ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, "listed: " + sheet.Error);
        Check.Contains("1. total_cents\n   " + Note + " Works out the total price in cents.\n   pub fn total_cents(quantity: Int, price: Int) -> Int\n", sheet.Output);
    }
}
