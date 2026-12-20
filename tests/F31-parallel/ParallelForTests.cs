using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Proved;

namespace Agni.Tests.Parallel;

internal static class ParallelForTests
{
    private const string Mapping = """
        async fn shifted(x: Int, offset: Int) -> Int
            requires x >= 0 and x <= 10 and offset == 10
            ensures result == x + offset
        {
            return x + offset
        }

        async fn mapped(xs: List<Int>, i: Int) -> List<Int>
            requires i >= 0 and i < xs.length
            ensures result.length == xs.length
            ensures result[i] == xs[i] + 10
        {
            let offset = 10
            return await parallel for x in xs { shifted(x, offset) }
        }

        async fn main() {
            let xs = [3, 1, 3, 0]
            let all = await mapped(xs, 1)
            let none: List<Int> = []
            let empty = await parallel for x in none { shifted(x, 10) }
            print("{all} {empty}")
        }

        """;

    [Test]
    private static async Task Parallel_for(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("async calls finish into a list in input order, including duplicates and an empty input", token =>
            BindingKit.SameEverywhereAsync("parallel-for", Mapping, "[13, 11, 13, 10] []\n", 0, null, token),
            cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("the list has one result per input and indexing selects the matching call", async token =>
        {
            await Task.Yield();
            var report = ProvedKit.Verify(Mapping, token);
            ProvedKit.IsProved(report, "mapped", "ensures result.length == xs.length");
            ProvedKit.IsProved(report, "mapped", "ensures result[i] == xs[i] + 10");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("an incorrect claim about a result slot stays unproved", async token =>
        {
            await Task.Yield();
            string wrong = Mapping.Replace("ensures result[i] == xs[i] + 10", "ensures result[i] == 11", StringComparison.Ordinal);
            var report = ProvedKit.Verify(wrong, token);
            Check.True(!ProvedKit.Promise(report, "mapped", "ensures result[i] == 11").Proved, "the result still depends on the input");
        }, cancellationToken).ConfigureAwait(false);
    }
}
