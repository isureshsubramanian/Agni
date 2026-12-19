using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class ReadingTests
{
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
