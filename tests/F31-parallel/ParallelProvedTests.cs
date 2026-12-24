using System.Text.Json;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Bounded;
using Agni.Tests.Proved;
using Agni.Tests.Tested;
using Agni.Tests.Tooling;

namespace Agni.Tests.Parallel;

internal static class ParallelProvedTests
{
    private const string Sums =
        "fn total(xs: List<Int>) -> Int\n    ensures result >= 0\n{\n    var sum = 0\n    for x in xs {\n        sum += x\n    }\n\n    return sum\n}\n\n"
        + "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\n"
        + "async fn both(xs: List<Int>) -> Int\n    ensures result == total(xs) + count(xs)\n{\n    let (a, b) = await parallel { total(xs), count(xs) }\n    return a + b\n}\n\n"
        + "fn main() {\n}\n";

    private const string Halves =
        "fn half(n: Int) -> Int\n    requires n > 0\n    ensures result == n / 2\n{\n    return n / 2\n}\n\n"
        + "fn twice(n: Int) -> Int\n    requires n >= 0 and n <= 1000\n    ensures result == n * 2\n{\n    return n * 2\n}\n\n"
        + "async fn both(n: Int) -> Int\n    requires n >= 1 and n <= 1000\n    ensures result == n * 2 + n / 2 + 1\n{\n"
        + "    let (a, b) = await parallel { twice(n), half(n) + 1 }\n    return a + b\n}\n\n"
        + "fn main() {\n}\n";

    private const string Honest =
        "fn guard(n: Int) -> Int\n    ensures n > 5\n{\n    assert n > 5\n    return n\n}\n\n"
        + "fn needs(n: Int) -> Int\n    requires n > 5\n{\n    return n\n}\n\n"
        + "async fn race(n: Int) -> Int {\n    let (a, b) = await parallel { guard(n), needs(n) }\n    return a + b\n}\n\n"
        + "fn half(n: Int) -> Int\n    requires n > 0\n    ensures result == n / 2\n{\n    return n / 2\n}\n\n"
        + "async fn fixed() -> Int {\n    let (a, b) = await parallel { half(0), half(4) }\n    return a + b\n}\n\n"
        + "async fn wrong(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n * 3\n{\n"
        + "    let (a, b) = await parallel { n * 2, n }\n    return a + b + 1\n}\n\n"
        + "async fn picked(n: Int) -> Int\n    requires n >= 2 and n <= 100\n    ensures result == n / 2 + 2\n{\n"
        + "    let (a, b) = await parallel { if n > 1 { half(n) } else { 0 }, 1 }\n    return a + b + 1\n}\n\n"
        + "fn main() {\n}\n";

    private const string Steps =
        "fn count(xs: List<Int>) -> Int\n    ensures result == xs.length\n{\n    return xs.length\n}\n\n"
        + "async fn steps(xs: List<Int>) -> Int\n    requires xs.length <= 3\n    ensures result == 2 * xs.length\n{\n"
        + "    let (n, m) = await parallel { count(xs), count(xs) }\n    var s = 0\n    var i = 0\n    while i < n {\n        s = s + 1\n        i = i + 1\n    }\n\n    return s + m\n}\n\n"
        + "fn main() {\n}\n";

    private const string Spread =
        "fn half(n: Int) -> Int\n    requires n > 0\n    ensures result == n / 2\n{\n    return n / 2\n}\n\n"
        + "async fn halves(xs: List<Int>) -> List<Int>\n    ensures result.length == xs.length\n{\n    let all = await parallel for x in xs { half(x) }\n    return all\n}\n\n"
        + "fn main() {\n}\n";

    [Test]
    private static async Task Parallel_proved_and_broken(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("results are the items' calls at the start point (sample S6)", async token =>
        {
            string sample = await ParallelSamplesTests.SampleAsync("s6-total-and-count.agni", token).ConfigureAwait(false);
            VerificationReport report = ProvedKit.Verify(sample.ReplaceLineEndings("\n"), token);
            ProvedKit.IsProved(report, "both", "ensures result == total(xs) + count(xs)");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a wrong promise of a function with a parallel block is Broken with its inputs", async token =>
        {
            VerificationReport report = await BoundedKit.PlainAsync(Sums.Replace("total(xs) + count(xs)\n", "total(xs) + count(xs) + 1\n", StringComparison.Ordinal), token).ConfigureAwait(false);
            PromiseVerdict both = ProvedKit.Promise(report, "both", "ensures result == total(xs) + count(xs) + 1");
            Check.True(both.IsBroken && !both.Proved, "Broken by running both to the end: " + both.Reason);
            Check.Equal("xs = []", both.Counterexample!.Shown, "the inputs that break it");
            Check.Contains("both broke its promise", both.Counterexample.Stop);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("items are checked where they start, with the values they take", async token =>
        {
            await Task.Yield();
            VerificationReport report = ProvedKit.Verify(Halves, token);
            ProvedKit.IsProved(report, "half", "requires n > 0");
            ProvedKit.IsProved(report, "twice", "requires n >= 0 and n <= 1000");
            ProvedKit.IsProved(report, "both", "ensures result == n * 2 + n / 2 + 1");
            ProvedKit.AllOverflowsProved(report, "both");
            Check.Equal(2, ProvedKit.Overflows(report, "both").Count, "the item's '+' is listed under both, with the block's own '+'");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a function that calls itself in its items finishes only when every call shrinks", async token =>
        {
            await Task.Yield();
            foreach ((string second, bool finishes) in (ValueTuple<string, bool>[])[("m", true), ("n", false)])
            {
                VerificationReport report = ProvedKit.Verify("async fn f(n: Int) -> Int\n    requires n >= 0 and n <= 5\n    ensures result == 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    let m = n - 1\n    let (a, b) = await parallel { f(m), f(" + second + ") }\n    return a + b\n}\n\n"
                    + "async fn user() -> Int\n    ensures result == 0\n{\n    return await f(3)\n}\n\nfn main() {\n}\n", token);
                foreach (string name in (string[])["f", "user"])
                {
                    PromiseVerdict promise = ProvedKit.Promise(report, name, "ensures result == 0");
                    Check.Equal(finishes, promise.Proved, name + " with f(" + second + "): " + promise.Reason);
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("wrong promises, sibling items and items the prover cannot follow are never Proved", async token =>
        {
            VerificationReport report = await BoundedKit.PlainAsync(Honest, token).ConfigureAwait(false);
            PromiseVerdict wrong = ProvedKit.Promise(report, "wrong", "ensures result == n * 3");
            Check.True(wrong.IsBroken && !wrong.Proved, "a wrong promise of an async fn is Broken by running it: " + wrong.Reason);
            Check.Equal("n = 0", wrong.Counterexample!.Shown, "the inputs that break it");
            ProvedKit.NotSure(report, "picked", "ensures result == n / 2 + 2", "it depends on a construct the prover does not model yet");
            PromiseVerdict needs = ProvedKit.Promise(report, "needs", "requires n > 5");
            Check.True(!needs.Proved, "a sibling item's promise is not a fact while the items run: " + needs.Reason);
            Check.Contains("in race", needs.Reason);
            PromiseVerdict half = ProvedKit.Promise(report, "half", "requires n > 0");
            Check.True(half.IsBroken, "half(0) in an item that takes no values is Broken: " + half.Reason);
            Check.Contains("the caller broke the promise requires n > 0 of half", half.Counterexample!.Stop);
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Bounded_and_generated_with_parallel(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("bounded follows the loop after the block", async token =>
        {
            VerificationReport plain = await BoundedKit.PlainAsync(Steps, token).ConfigureAwait(false);
            BoundedKit.NotBounded(plain, "steps", "ensures result == 2 * xs.length");
            VerificationReport ends = await BoundedKit.VerifyAsync(Steps, 4, token).ConfigureAwait(false);
            ProvedKit.IsProved(ends, "steps", "ensures result == 2 * xs.length");
            VerificationReport cut = await BoundedKit.VerifyAsync(Steps, 2, token).ConfigureAwait(false);
            BoundedKit.IsBounded(cut, "steps", "ensures result == 2 * xs.length", 2);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("generated tests on a file with parallel blocks", async token =>
        {
            GeneratedReport report = await GeneratedKit.RunAsync(Halves, token).ConfigureAwait(false);
            GeneratedKit.Survives(report, "half");
            GeneratedKit.Survives(report, "twice");
            GeneratedKit.Survives(report, "both");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a generated failing test compiles in a file with a parallel block", async token =>
        {
            using CliKit kit = CliKit.Open("f31-generated-broken");
            await kit.WriteAsync("broken.agni", Honest, token).ConfigureAwait(false);
            ProcessResult generated = await kit.AgniAsync(token, "test", "broken.agni", "--generated").ConfigureAwait(false);
            Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
            Check.Contains("saved as the test \"guard generated failing input\"", generated.Output);
            ProcessResult replay = await kit.AgniAsync(token, "test", "broken.agni", "guard generated failing input").ConfigureAwait(false);
            Check.Equal(1, replay.ExitCode, replay.Output + replay.Error);
            Check.Contains("FAIL  guard generated failing input", replay.Output);
            Check.Contains("assert failed in n > 5", replay.Output);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a saved test awaits the broken function that runs a parallel block", async token =>
        {
            using CliKit kit = CliKit.Open("f31-generated-async");
            const string source = """
                async fn note(n: Int) {
                    print("{n}")
                }

                async fn broken(n: Int) -> Int
                    ensures result != n
                {
                    let (kept, _) = await parallel { n, note(n) }
                    return kept
                }

                """;
            string path = await kit.WriteAsync("broken.agni", source, token).ConfigureAwait(false);
            ProcessResult generated = await kit.AgniAsync(token, "test", "broken.agni", "--generated").ConfigureAwait(false);
            Check.Equal(1, generated.ExitCode, generated.Output + generated.Error);
            Check.Contains("saved as the test \"broken generated failing input\"", generated.Output + generated.Error);
            string saved = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
            Check.Contains("let _ = await broken(", saved);
            ProcessResult replay = await kit.AgniAsync(token, "test", "broken.agni").ConfigureAwait(false);
            Check.Equal(1, replay.ExitCode, replay.Output + replay.Error);
            Check.Contains("FAIL  broken generated failing input", replay.Output);
            Check.Contains("broken broke its promise ensures result != n", replay.Output);
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Verify_json_for_parallel(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("items are listed under their function with line and column", async token =>
        {
            using CliKit kit = CliKit.Open("f31-verify-json");
            await kit.WriteAsync("halves.agni", Halves, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "halves.agni", "--json").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement root = document.RootElement;
            Check.Equal("5 of 6 promises proved; 4 of 4 arithmetic checks proved.", root.GetProperty("summary").GetString(), "summary");
            JsonElement[] mine = [.. root.GetProperty("arithmetic").EnumerateArray()
                .Where(static a => a.GetProperty("function").GetString() == "both")];
            Check.Equal(2, mine.Length, "both has two arithmetic checks");
            Check.Equal(19, mine[0].GetProperty("line").GetInt32(), "line of the item's '+'");
            Check.Equal(53, mine[0].GetProperty("column").GetInt32(), "column of the item's '+'");
            Check.Equal("Proved", mine[0].GetProperty("verdict").GetString(), "verdict of the item's '+'");
            JsonElement ensures = root.GetProperty("promises").EnumerateArray()
                .Single(static p => p.GetProperty("function").GetString() == "both" && p.GetProperty("kind").GetString() == "ensures");
            Check.Equal("Proved", ensures.GetProperty("verdict").GetString(), "verdict of both's ensures");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("parallel for is followed as a loop and stays honest", async token =>
        {
            using CliKit kit = CliKit.Open("f31-verify-json-for");
            await kit.WriteAsync("spread.agni", Spread, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "spread.agni", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, "exit code: half(0) is really called for xs = [0]. " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement[] promises = [.. document.RootElement.GetProperty("promises").EnumerateArray()];
            JsonElement requires = promises.Single(static p => p.GetProperty("function").GetString() == "half" && p.GetProperty("kind").GetString() == "requires");
            Check.Equal("Broken", requires.GetProperty("verdict").GetString(), "half(x) for any item x, replayed by running halves");
            Check.Contains("the call on line 11, column 44 in halves fails when run with xs = [0]", requires.GetProperty("reason").GetString() ?? string.Empty);
            JsonElement length = promises.Single(static p => p.GetProperty("function").GetString() == "halves");
            Check.Equal("Proved", length.GetProperty("verdict").GetString(), "the result list of parallel for");
            Check.True(!document.RootElement.GetProperty("arithmetic").EnumerateArray()
                .Any(static a => a.GetProperty("function").GetString() == "halves"), "the generated increments are hidden");
            VerificationReport report = ProvedKit.Verify(Spread, token);
            int[] incrementSites = [.. report.Results
                .Where(static r => r.Obligation.Function == "halves" && r.Obligation.Operation is { IsLoopIncrement: true })
                .Select(static r => r.Obligation.Operation!.Span.Start).Distinct()];
            Check.Equal(2, incrementSites.Length, "both counter increments still have proof results at distinct sites");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("inlined parallel item keeps its range check verdict and falsifies allProved", async token =>
        {
            using CliKit kit = CliKit.Open("f31-verify-json-range");
            const string rangeItem = """
                type Qty = Int where value >= 1

                record Batch {
                    count: Qty
                }

                async fn main() {
                    let raw = 0
                    let (batch, _) = await parallel { Batch(count: raw), raw }
                    print("{batch.count}")
                }

                """;
            await kit.WriteAsync("range.agni", rangeItem, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "range.agni", "--all-proved", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, "exit code. " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement root = document.RootElement;
            Check.True(!root.GetProperty("allProved").GetBoolean(), "allProved must be false when an inlined item fails a range check");
            Check.Contains("0 of 1 range fit check proved, 1 broken", root.GetProperty("summary").GetString() ?? string.Empty);
            JsonElement range = root.GetProperty("rangeFits").EnumerateArray().Single();
            Check.Equal("main", range.GetProperty("function").GetString(), "attributed to enclosing function");
            Check.Equal("Qty", range.GetProperty("type").GetString(), "range type");
            Check.Equal("value >= 1", range.GetProperty("text").GetString(), "range rule");
            Check.Equal(9, range.GetProperty("line").GetInt32(), "range check line");
            Check.Equal("Broken", range.GetProperty("verdict").GetString(), "range check verdict");
        }, cancellationToken).ConfigureAwait(false);
    }
}
