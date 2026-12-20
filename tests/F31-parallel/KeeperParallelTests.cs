using Agni.Emit;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Parallel;

internal static class KeeperParallelTests
{
    private const string FileName = "keepers-parallel.agni";

    [Test]
    private static async Task Keepers_used_from_parallel_items(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] rows =
        [
            ("a counter visited from fixed and per-item parallel work keeps every add",
                "keeper Counter {\n    var n: Int\n    var visits: Int\n\n    invariant visits >= 0\n\n"
                + "    mut fn add(k: Int) {\n        n += k\n        visits += 1\n    }\n}\n\n"
                + "fn add_many(c: Counter, k: Int) -> Int {\n    var done = 0\n    for i in 0..2000 {\n        with c {\n            mut c.add(k)\n        }\n        done += 1\n    }\n\n    return done\n}\n\n"
                + "async fn main() {\n    let c = Counter(n: 0, visits: 0)\n    let (a, b, d) = await parallel { add_many(c, 1), add_many(c, 2), add_many(c, 3) }\n"
                + "    let more = await parallel for k in [4, 5, 6, 7] { add_many(c, k) }\n"
                + "    let seen = with c {\n        \"n {c.n} visits {c.visits}\"\n    }\n    print(\"{a + b + d} {more}\")\n    print(seen)\n}\n",
                "6000 [2000, 2000, 2000, 2000]\nn 56000 visits 14000\n"),
            ("items check and take from one stock inside one visit, never taking more than it holds",
                "keeper Stock {\n    var on_hand: Int\n    var taken: Int\n\n    invariant on_hand >= 0\n\n"
                + "    mut fn take(k: Int)\n        requires k <= on_hand\n        ensures on_hand == old(on_hand) - k\n    {\n        on_hand -= k\n        taken += k\n    }\n}\n\n"
                + "fn take_all(s: Stock, k: Int) -> Int {\n    var got = 0\n    for i in 0..1000 {\n        let ok = with s {\n            if k <= s.on_hand {\n                mut s.take(k)\n                true\n            } else {\n                false\n            }\n        }\n"
                + "        if ok {\n            got += k\n        }\n    }\n\n    return got\n}\n\n"
                + "async fn main() {\n    let s = Stock(on_hand: 2500, taken: 0)\n    let (a, b, c, d) = await parallel { take_all(s, 1), take_all(s, 1), take_all(s, 1), take_all(s, 1) }\n"
                + "    let left = with s {\n        \"left {s.on_hand} taken {s.taken}\"\n    }\n    print(\"got {a + b + c + d}\")\n    print(left)\n}\n",
                "got 2500\nleft 0 taken 2500\n"),
        ];

        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, token => RunsBothWaysAsync(row.Source, row.Output, token), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task RunsBothWaysAsync(string source, string expected, CancellationToken cancellationToken)
    {
        CoreKit.Run interpreted = await CoreKit.RunAsync(source, cancellationToken, path: FileName).ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        Check.Equal(expected, interpreted.Output, "what the interpreter printed");

        using CodeGenKit kit = CodeGenKit.Open("f31keepers");
        ProgramFiles files = await kit.CompileOrFailAsync(source, FileName, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.RunAsync(files, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
        Check.Equal(expected, run.Output, "what the compiled program printed");
        Check.Equal(string.Empty, run.Error, "standard error");
    }
}
