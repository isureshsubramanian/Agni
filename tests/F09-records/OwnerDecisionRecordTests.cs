using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Records;

internal static class OwnerDecisionRecordTests
{
    private const string Order = "record Order {\n    cents: Int\n\n    fn tax() -> Int {\n        return cents / 10\n    }\n\n    fn with_tax(extra: Int) -> Int {\n        return cents + tax() + extra\n    }\n\n    fn total() -> Int {\n        return with_tax(extra: 1)\n    }\n}\n\n";

    [Test]
    private static async Task D208_bare_calls_resolve_to_the_receiving_records_functions(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("d208", Order + "fn main() {\n    let o = Order(cents: 200)\n    let p = Order(cents: 50)\n    print(\"{o.total()} {p.total()}\")\n}\n", "221 56\n"),
            ("d208two", "record A {\n    n: Int\n\n    fn size() -> Int {\n        return n\n    }\n\n    fn twice() -> Int {\n        return size() * 2\n    }\n}\n\n"
            + "record B {\n    n: Int\n\n    fn size() -> Int {\n        return n + 100\n    }\n\n    fn twice() -> Int {\n        return size() * 2\n    }\n}\n\n"
            + "fn main() {\n    print(\"{A(n: 1).twice()} {B(n: 1).twice()}\")\n}\n", "2 202\n"),
        ];
        foreach (var row in rows)
        {
            try
            {
                Accepted(CheckText(row.Source));
                await RecordsKit.RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task D208_a_top_level_function_named_like_a_record_function_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = Order + "fn tax() -> Int {\n    return 0\n}\n\nfn main() {\n    print(\"{tax()}\")\n}\n";
        Diagnostic clash = RejectedWith(text, DiagnosticCodes.FunctionNamedLikeMember);
        Check.Equal("tax", Underlined(clash), "the top-level function's name is underlined");
        Check.Equal(1, clash.Related.Count, "the record's function is shown");
        Check.Contains("'tax' is already the name of a function of the record 'Order'", clash.Message);
    }

    [Test]
    private static async Task D209_a_record_that_holds_itself_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic direct = RejectedWith("record Node {\n    number: Int\n    next: Node\n}\n\nfn main() {\n    print(\"a\")\n}\n", DiagnosticCodes.RecordContainsItself);
        Check.Equal("Node", Underlined(direct), "the field's type is underlined");
        Diagnostic chain = RejectedWith("record A {\n    b: B\n}\n\nrecord B {\n    c: C\n}\n\nrecord C {\n    a: A\n}\n\nrecord D {\n    a: A\n}\n\nfn main() {\n    print(\"a\")\n}\n", DiagnosticCodes.RecordContainsItself);
        Check.Contains("A holds B, which holds C, which holds A", chain.Message);
    }

    [Test]
    private static async Task D209_a_chain_through_a_choice_with_another_case_is_accepted(CancellationToken cancellationToken)
    {
        string text = "choice Chain {\n    Empty\n    More(item: Item)\n}\n\nrecord Item {\n    number: Int\n    rest: Chain\n}\n\n"
            + "fn count(c: Chain) -> Int {\n    return match c {\n        Empty => 0\n        More(item) => 1 + count(item.rest)\n    }\n}\n\n"
            + "fn main() {\n    let c = More(item: Item(number: 1, rest: More(item: Item(number: 2, rest: Empty))))\n    print(\"{count(c)}\")\n}\n";
        Accepted(CheckText(text));
        await RecordsKit.RunsAsync("d209choice", text, "2\n", cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task D213_record_fields_and_choice_cases_go_one_per_line_without_commas(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "record P {\n    x: Int\n    y: Int\n}\n\nchoice Color { Red, Green }\n\nchoice Shape {\n    Circle(radius: Float)\n    Square(side: Float)\n}\n",
            "record P {\n    x: Int,\n    y: Int,\n}\n\nchoice Color { Red, Green }\n\nchoice Shape {\n    Circle(radius: Float),\n    Square(side: Float),\n}\n");
    }
}
