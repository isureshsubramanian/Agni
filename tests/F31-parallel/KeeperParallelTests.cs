using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.Functions;
using Agni.Tests.Keepers;

namespace Agni.Tests.Parallel;

internal static class KeeperParallelTests
{
    private const string FileName = "keepers-parallel.agni";

    [Test]
    private static async Task Keepers_used_from_parallel_items(CancellationToken cancellationToken)
    {
        (string Name, string Source, string[] Outputs)[] rows =
        [
            ("S1: two sells from parallel items, never both selling more than the stock holds",
                string.Empty,
                ["true false\n", "false true\n"]),
            ("items check and take from one stock inside one visit, never taking more than it holds",
                "keeper Stock {\n    var on_hand: Int\n    var taken: Int\n\n    invariant on_hand >= 0\n\n"
                + "    mut fn take(k: Int)\n        requires k <= on_hand\n        ensures on_hand == old(on_hand) - k\n    {\n        on_hand -= k\n        taken += k\n    }\n}\n\n"
                + "fn take_all(s: Stock, k: Int) -> Int {\n    var got = 0\n    for i in 0..1000 {\n        let ok = with s {\n            if k <= s.on_hand {\n                mut s.take(k)\n                true\n            } else {\n                false\n            }\n        }\n"
                + "        if ok {\n            got += k\n        }\n    }\n\n    return got\n}\n\n"
                + "async fn main() {\n    let s = Stock(on_hand: 2500, taken: 0)\n    let (a, b, c, d) = await parallel { take_all(s, 1), take_all(s, 1), take_all(s, 1), take_all(s, 1) }\n"
                + "    let left = with s {\n        \"left {s.on_hand} taken {s.taken}\"\n    }\n    print(\"got {a + b + c + d}\")\n    print(left)\n}\n",
                ["got 2500\nleft 0 taken 2500\n"]),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                string source = row.Source.Length > 0 ? row.Source : await KeeperSamplesTests.SampleAsync("s1-sell.agni", token).ConfigureAwait(false);
                await RunsBothWaysAsync(source, row.Outputs, token).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task RunsBothWaysAsync(string source, string[] expected, CancellationToken cancellationToken)
    {
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: FileName).ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        Check.Equal(expected[0], interpreted.Output, "what the interpreter printed: it runs items one after another, in written order");

        using CodeGenKit kit = CodeGenKit.Open("f31keepers");
        ProgramFiles files = await kit.CompileOrFailAsync(source, FileName, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
        Check.True(expected.Contains(run.Output), "what the compiled program printed is one of the expected outputs: " + run.Output);
        Check.Equal(string.Empty, run.Error, "standard error");
    }
}
