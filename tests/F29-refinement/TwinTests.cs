using System.Text.Json;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Refinement;

internal static class TwinTests
{
    private static readonly string Intent = new string('/', 2) + " Implements the operation for this module.\n";

    private const string AbsSimple = """
        pub fn abs_diff(a: Int, b: Int) -> Int
            requires -100 <= a and a <= 100 and -100 <= b and b <= 100
        {
            if a >= b {
                return a - b
            }
            return b - a
        }
        """;

    private const string AbsFast = "pub fn abs_diff(a: Int, b: Int) -> Int { return a - b }";

    private const string ContainsSimple = """
        pub fn contains(xs: List<Int>, target: Int) -> Bool
            requires is_sorted(xs)
        {
            for i in 0..xs.length {
                if xs[i] == target {
                    return true
                }
            }
            return false
        }
        """;

    private const string ContainsFast = """
        pub fn contains(xs: List<Int>, target: Int) -> Bool {
            var lo = 0
            var hi = xs.length
            while lo < hi {
                let mid = lo + (hi - lo) / 2
                if xs[mid] == target {
                    return true
                }
                if xs[mid] < target {
                    lo = mid + 1
                } else {
                    hi = mid
                }
            }
            return false
        }
        """;

    private const string PowerSimple = """
        pub fn power(b: Int, e: Int) -> Int
            requires -3 <= b and b <= 3 and 0 <= e and e <= 10
        {
            var answer = 1
            for i in 0..e {
                answer *= b
            }
            return answer
        }
        """;

    private const string PowerFast = """
        pub fn power(b: Int, e: Int) -> Int {
            var answer = 1
            var factor = b
            var left = e
            while left > 0 {
                if left % 2 == 1 {
                    answer *= factor
                }
                left /= 2
                if left > 0 {
                    factor *= factor
                }
            }
            return answer
        }
        """;

    private const string SameMut = "pub fn update(mut n: Int) { n = 2 }";
    private const string DifferentMut = "pub fn update(mut n: Int) { n = 3 }";

    [Test]
    private static Task Verify_twins(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("R2 bounded binary search", token => VerifyAsync(ContainsSimple, ContainsFast, "Bounded", token, "--bounded", "6")),
                ("R3 power", token => VerifyAsync(PowerSimple, PowerFast, null, token)),
                ("R4 nearest counterexample", AbsAsync),
                ("mut parameter without a result", token => VerifyAsync(SameMut, DifferentMut, "Broken", token)),
                ("mut parameter as well as a result", token => VerifyAsync(
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 0 }",
                    "pub fn update(mut n: Int) -> Int { n = 3\n return 0 }", "Broken", token)),
                ("all proved includes equal twins", token => VerifyAsync(SameMut, SameMut, "Proved", token, "--all-proved")),
                ("all proved includes open twins", token => VerifyAsync(
                    "pub fn answer() -> Int { while false {}\n return 0 }",
                    "pub fn answer() -> Int { return 0 }", "not sure", token, "--all-proved")),
                ("R1 loop and formula", SumAsync),
            ], cancellationToken);

    [Test]
    private static Task Generate_twins(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("R2 binary search", token => GeneratedAsync(ContainsSimple, ContainsFast, "tested", token)),
                ("R4 shrinks and only saves on request", SaveAsync),
                ("mut parameter difference", token => GeneratedAsync(SameMut, DifferentMut, "broken", token)),
                ("checks both return and mutable arguments", token => GeneratedAsync(
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 0 }",
                    "pub fn update(mut n: Int) -> Int { n = 2\n return 1 }", "broken", token)),
                ("refines dependency is tested", DependencyAsync),
            ], cancellationToken);

    private static async Task SumAsync(CancellationToken cancellationToken)
    {
        const string simple = """
            pub fn sum_to(n: Int) -> Int
                requires 0 <= n and n <= 100
                ensures 2 * result == n * (n + 1)
            {
                var sum = 0
                for i in 0..n
                    invariant 0 <= i and i <= n
                    invariant 2 * sum == i * (i + 1)
                {
                    sum += i + 1
                }
                return sum
            }
            """;
        const string fast = "pub fn sum_to(n: Int) -> Int { return n * (n + 1) / 2 }";
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("sums.proof.agni", """
            use fast
            use simple

            lemma same_sum(n: Int)
                requires 0 <= n and n <= 100
                ensures fast.sum_to(n) == simple.sum_to(n)
            {
                let a = fast.sum_to(n)
                let b = simple.sum_to(n)
                assert 2 * a == n * (n + 1)
                assert 2 * b == n * (n + 1)
                assert 2 * a == 2 * b
                assert a == b
            }
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "sums.proof.agni", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        Check.Equal("Proved", Twin(json).GetProperty("verdict").GetString(), result.Output + result.Error);
    }

    private static async Task AbsAsync(CancellationToken cancellationToken)
    {
        JsonElement twin = await VerifyAsync(AbsSimple, AbsFast, "Broken", cancellationToken, "--compiled").ConfigureAwait(false);
        JsonElement inputs = twin.GetProperty("counterexample").GetProperty("inputs");
        Check.Equal("0", inputs[0].GetProperty("value").GetString());
        Check.Equal("1", inputs[1].GetProperty("value").GetString());
    }

    private static async Task<JsonElement> VerifyAsync(string simple, string fast, string? expected, CancellationToken cancellationToken, params string[] options)
    {
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", "fast.agni", "--json", .. options]).ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement twin = Twin(json);
        string verdict = twin.GetProperty("verdict").GetString()!;
        if (expected is null)
        {
            Check.True(verdict is "Proved" or "not sure", result.Output);
        }
        else
        {
            Check.Equal(expected, verdict, result.Output + result.Error);
        }

        if (options.Contains("--all-proved"))
        {
            Check.Equal(expected == "Proved" ? 0 : 1, result.ExitCode, result.Output + result.Error);
        }

        return twin.Clone();
    }

    private static JsonElement Twin(JsonDocument json) => json.RootElement.GetProperty("promises").EnumerateArray()
        .Single(p => p.GetProperty("kind").GetString() == "twin");

    private static async Task GeneratedAsync(string simple, string fast, string expected, CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(simple, fast, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated", "--json").ConfigureAwait(false);
        using JsonDocument json = JsonDocument.Parse(result.Output);
        JsonElement twin = json.RootElement.GetProperty("functions").EnumerateArray().Single();
        Check.Equal(expected, twin.GetProperty("outcome").GetString(), result.Output + result.Error);
    }

    private static async Task SaveAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(AbsSimple, AbsFast, cancellationToken).ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, "fast.agni");
        string before = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        ProcessResult shown = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated").ConfigureAwait(false);
        Check.Equal(1, shown.ExitCode, shown.Output + shown.Error);
        Check.Contains("a = 0, b = 1", shown.Output);
        Check.Equal(before, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        ProcessResult saved = await kit.AgniAsync(cancellationToken, "test", "fast.agni", "--generated", "--save").ConfigureAwait(false);
        Check.Contains("saved as the test", saved.Output);
        ProcessResult repeated = await kit.AgniAsync(cancellationToken, "test", "fast.agni").ConfigureAwait(false);
        Check.Equal(1, repeated.ExitCode, repeated.Output + repeated.Error);
        Check.Contains("assert failed", repeated.Output);
    }

    private static async Task DependencyAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = await OpenAsync(SameMut, SameMut, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", "use fast\nfn main() {}", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "app.agni", "--generated").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        Check.Contains("fast.update", result.Output);
        Check.Contains("same answers as simple.update", result.Output);
    }

    private static async Task<CliKit> OpenAsync(string simple, string fast, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open("twins");
        try
        {
            await kit.WriteAsync("simple.agni", Intent + simple, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("fast.agni", "refines simple\n" + Intent + fast, cancellationToken).ConfigureAwait(false);
            return kit;
        }
        catch
        {
            kit.Dispose();
            throw;
        }
    }
}
