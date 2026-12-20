using Agni.SpecQuality;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class ReadingTests
{
    [Test(Smoke = true)]
    private static Task Promises_keep_their_meaning_in_plain_readings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plain wording", Promises_read_in_plain_words),
                ("unchecked contains", Unchecked_sheets_read_contains_the_same_way),
                ("equivalence grouping", BooleanReadingPropertyTests.An_equivalence_inside_and_reads_differently_from_an_and_inside_an_equivalence),
            ], cancellationToken);

    private static async Task Promises_read_in_plain_words(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Expected)[] rows =
        [
            ("contains", "stock.contains(name)", "stock contains name"),
            ("not contains", "not seen.contains(n)", "it is not true that seen contains n"),
            ("contains on a field", "order.items.contains(n + 1)", "the items of order contains n plus 1"),
            ("contains inside and", "n >= 0 and stock.contains(name)", "n is at least 0 and stock contains name"),
            (">=", "result >= 0", "the result is at least 0"),
            ("<=", "result <= high", "the result is at most high"),
            ("> and <", "n > low and n < high", "n is more than low and n is less than high"),
            ("!=", "result != n", "the result is not n"),
            ("range written x >= a and x <= b", "result >= low and result <= high", "the result is from low to high"),
            ("range written a <= x and x <= b", "low <= result and result <= high", "the result is from low to high"),
            ("numbers with separators", "result >= -1000 and result <= 1_000_000", "the result is from -1,000 to 1,000,000"),
            ("not a or b", "not (n < low) or result == low", "if n is less than low, then the result is low"),
            ("a Bool result", "result == (n >= 18)", "the result is true exactly when n is at least 18"),
            ("not", "not (n == low)", "it is not true that n is low"),
            ("brackets kept", "result == n * (low + high)", "the result is n times (low plus high)"),
            ("divided and minus", "result == n / 2 - low", "the result is n divided by 2 minus low"),
            ("remainder", "n % 2 == 0", "the remainder of n divided by 2 is 0"),
            ("match in one line", "match n { _ => result == high }", "otherwise: the result is high"),
            ("match with else", "match n {\n    0 => result == low\n    else => result == high\n}",
                "when n is 0: the result is low; otherwise: the result is high"),
            ("match over several lines", "match discount {\n    NoDiscount => result == 0\n    PercentOff(p) => result <= p\n}",
                "when discount is NoDiscount: the result is 0; when discount is PercentOff(p): the result is at most p"),
            ("a call stays as written", "result == abs(n)", "the result is abs(n)"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(row.Expected, Reading(row.Source), row.Label);
        }
    }

    private static async Task Unchecked_sheets_read_contains_the_same_way(CancellationToken cancellationToken)
    {
        await Task.Yield();
        ContractSheet sheet = Sheet(
            "fn restock(mut stock: Map<Text, Int>, name: Text, words: List<Text>, seen: Set<Text>)\n    requires stock.contains(name)\n    requires words.contains(name)\n    ensures seen.contains(name)\n{\n}\n");
        Check.Equal("Needs: stock contains name; words contains name. Guarantees: seen contains name.", sheet.Functions[0].Reading, "read alike when the sheet is built without the checked program, which knows no map");
    }
}
