using Agni.Core;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Sequences;

internal static class SequenceRunTests
{
    private const string Evens = """
        fn evens(limit: Int) -> Seq<Int>
            requires limit >= 0
        {
            for i in 0..limit {
                if i % 2 == 0 { yield i }
            }
        }

        """;

    private const string Naturals = """
        fn naturals() -> Seq<Int> {
            var n = 0
            while true {
                print("making {n}")
                yield n
                n += 1
            }
        }

        """;

    [Test]
    private static Task Sequence_runs(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("finite", token => InterpretedAsync(Evens + """
            fn main() {
                for i in evens(5) { print("{i}") }
            }
            """, "0\n2\n4\n", token)),
        ("endless with an early break", token => InterpretedAsync(Naturals + """
            fn main() {
                let items = naturals()
                print("ready")
                for i in items {
                    print("got {i}")
                    if i == 1 { break }
                }
            }
            """, "ready\nmaking 0\ngot 0\nmaking 1\ngot 1\n", token)),
        ("nested sequences", token => InterpretedAsync(Evens + """
            fn pairs(n: Int) -> Seq<Int> {
                for a in evens(n) {
                    for b in evens(a) { yield a * 100 + b }
                }
            }
            fn main() {
                for item in pairs(5) { print("{item}") }
            }
            """, "200\n400\n402\n", token)),
        ("restart after break with saved arguments", token => InterpretedAsync(Evens + """
            fn main() {
                var limit = 5
                let items = evens(limit)
                limit = 1
                for i in items {
                    print("{i}")
                    break
                }
                for i in items { print("{i}") }
                print("limit = {limit}")
            }
            """, "0\n0\n2\n4\nlimit = 1\n", token)),
        ("to_list consumes once through a record field", token => InterpretedAsync("""
            record Holder { source: Seq<Int> }
            fn items() -> Seq<Int> {
                print("start")
                yield 4
                yield 5
                print("end")
            }
            fn collect<T>(s: Seq<T>) -> List<T> { return s.to_list() }
            fn main() {
                let h = Holder(source: items())
                let sources: List<Seq<Int>> = [h.source]
                let values = collect(sources[0])
                print("{values.length}: {values[0]}, {values[1]}")
            }
            """, "start\nend\n2: 4, 5\n", token)),
        ("continue, break and return in a producer", token => InterpretedAsync(Evens + """
            fn pick() -> Seq<Int> {
                for i in evens(7) {
                    if i == 0 { continue }
                    yield i
                    if i == 4 { break }
                }
                for i in evens(4) {
                    yield i
                    return
                }
            }
            fn main() {
                for item in pick() { print("{item}") }
            }
            """, "2\n4\n0\n", token)),
        ("requires fails at the call", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                fn checked_items(n: Int) -> Seq<Int>
                    requires n >= 0
                {
                    print("producer")
                    yield n
                }
                fn main() {
                    let _ = checked_items(-1)
                    print("after call")
                }
                """, token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "outcome");
            Check.True(run.Result.StopMessage?.Contains("core.agni:8:13", StringComparison.Ordinal) == true, run.Result.StopMessage ?? "stop message");
            Check.Equal(string.Empty, run.Output, "neither the producer nor the next statement runs");
        }),
        ("external call checks requires", async token =>
        {
            CoreRunResult result = await CoreKit.CallAsync(Evens, "evens", [-1L], token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, result.Outcome, "outcome");
            Check.True(result.StopMessage?.Contains("requires limit >= 0", StringComparison.Ordinal) == true, result.StopMessage ?? "stop message");
        }),
        ("invariant stops before requesting another item", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync(Naturals + """
                fn main() {
                    var count = 0
                    for _ in naturals()
                        invariant count == 0
                    {
                        count += 1
                    }
                }
                """, token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, run.Result.Outcome, "outcome");
            Check.True(run.Result.StopMessage?.Contains("invariant count == 0", StringComparison.Ordinal) == true, run.Result.StopMessage ?? "stop message");
            Check.Equal("making 0\n", run.Output, "only one item requested");
        }),
        ("step budget stops a producer before its first yield", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                fn waiting() -> Seq<Int> {
                    var reading = true
                    while reading {}
                    yield 1
                }
                fn main() {
                    for item in waiting() { print("{item}") }
                }
                """, token, new CoreRunLimits { StepBudget = 30 }).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.OutOfSteps, run.Result.Outcome, "outcome");
            Check.Equal(31L, run.Result.Steps, "step budget");
            Check.Equal(string.Empty, run.Output, "no item produced");
        }),
        ("nested producer resumes count toward call depth", async token =>
        {
            CoreKit.Run run = await CoreKit.RunAsync("""
                fn descend(n: Int) -> Seq<Int> {
                    if n == 0 {
                        yield n
                    } else {
                        for i in descend(n - 1) { yield i }
                    }
                }
                fn main() {
                    for i in descend(100) { print("{i}") }
                }
                """, token, new CoreRunLimits { MaxCallDepth = 8 }).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.TooDeep, run.Result.Outcome, "outcome");
            Check.Equal(string.Empty, run.Output, "no item passed through the depth limit");
        }),
        ("a sequence loop cannot hide a broken guarantee from verification", token =>
        {
            CoreProgram program = CoreKit.Lower(Evens + """
                fn wrong() -> Int
                    ensures result == 0
                {
                    var total = 0
                    for i in evens(3) { total += i }
                    return total
                }
                """);
            VerificationReport report = Verifier.Verify(program, token);
            Check.True(!report.Promises.Single(promise => promise.Function == "wrong").Proved, "the sequence loop changes the result");
            return Task.CompletedTask;
        }),
    ], cancellationToken);

    private static async Task InterpretedAsync(string source, string output, CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(output, run.Output, "interpreter output");
    }
}
