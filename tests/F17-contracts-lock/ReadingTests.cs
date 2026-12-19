using Agni.SpecQuality;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class ReadingTests
{
    [Test]
    private static async Task Contains_reads_in_plain_words_for_lists_maps_and_sets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("stock contains name", Reading("stock.contains(name)"), "contains");
        Check.Equal("it is not true that seen contains n", Reading("not seen.contains(n)"), "not contains");
        Check.Equal("the items of order contains n plus 1", Reading("order.items.contains(n + 1)"), "contains on a field");
        Check.Equal("n is at least 0 and stock contains name", Reading("n >= 0 and stock.contains(name)"), "contains inside and");
        ContractSheet sheet = Sheet(
            "fn restock(mut stock: Map<Text, Int>, name: Text, words: List<Text>, seen: Set<Text>)\n    requires stock.contains(name)\n    requires words.contains(name)\n    ensures seen.contains(name)\n{\n}\n");
        Check.Equal("Needs: stock contains name; words contains name. Guarantees: seen contains name.", sheet.Functions[0].Reading, "read alike when the sheet is built without the checked program, which knows no map");
    }

    [Test(Smoke = true)]
    private static async Task Comparisons_and_ranges_read_in_plain_words(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("the result is at least 0", Reading("result >= 0"), ">=");
        Check.Equal("the result is at most high", Reading("result <= high"), "<=");
        Check.Equal("n is more than low and n is less than high", Reading("n > low and n < high"), "> and <");
        Check.Equal("the result is not n", Reading("result != n"), "!=");
        Check.Equal("the result is from low to high", Reading("result >= low and result <= high"), "range written x >= a and x <= b");
        Check.Equal("the result is from low to high", Reading("low <= result and result <= high"), "range written a <= x and x <= b");
        Check.Equal("the result is from -1,000 to 1,000,000", Reading("result >= -1000 and result <= 1_000_000"), "numbers with separators");
    }

    [Test]
    private static async Task Implications_and_true_exactly_when_read_as_sentences(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("if n is less than low, then the result is low", Reading("not (n < low) or result == low"), "not a or b");
        Check.Equal("the result is true exactly when n is at least 18", Reading("result == (n >= 18)"), "a Bool result");
        Check.Equal("it is not true that n is low", Reading("not (n == low)"), "not");
    }

    [Test]
    private static async Task Arithmetic_keeps_its_brackets_and_reads_operators_as_words(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Check.Equal("the result is n times (low plus high)", Reading("result == n * (low + high)"), "brackets kept");
        Check.Equal("the result is n divided by 2 minus low", Reading("result == n / 2 - low"), "divided and minus");
        Check.Equal("the remainder of n divided by 2 is 0", Reading("n % 2 == 0"), "remainder");
        Check.Equal("the result is abs(n)", Reading("result == abs(n)"), "a call stays as written");
    }
}
