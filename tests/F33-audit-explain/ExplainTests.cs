using System.Text.Json;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;

namespace Agni.Tests.AuditExplain;

internal static class ExplainTests
{
    private static Task<string> ReadGoalsAsync(CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F33-audit-explain", "Samples", "goals.agni"), cancellationToken);

    [Test]
    private static async Task Explain_by_line(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("explain-line");
        await kit.WriteAsync("goals.agni", await ReadGoalsAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("range-fit.agni", """
            type Qty = Int where value > 0
            fn main() {
                var t = 0
                let q: Qty = t
                print("{q}")
            }
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("match.agni", """
            fn pick(n: Int) -> Int
                ensures match n {
                    0 => result == 0
                    _ => result == n
                }
            {
                return n
            }
            """, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("range.agni", "type Parts = Int where value >= 1 and value <= 12\n\nfn rest(n: Int, p: Parts) -> Int\n    requires n >= 0\n    ensures result < 11\n{\n    return n % p\n}\n", cancellationToken).ConfigureAwait(false);
        (string[] Args, string[] Expected, string? Absent)[] rows =
        [
            (["explain", "goals.agni:3"], ["Goal: ensures result > 0", "n == x + 1", "n > 0", "Verdict: Proved", "Reason:"], "Breaking input:"),
            (["explain", "goals.agni:12"], ["Goal: ensures result > 0", "x == 0", "Verdict: Broken", "Reason:", "Breaking input: wrong with x = 0"], null),
            (["explain", "goals.agni:6"], ["Goal: assert n > 0", "n == x + 1", "Verdict: Proved", "Reason:"], "Known: n > 0"),
            (["explain", "goals.agni:23"], ["Goal: assert x + 1 > 0", "'+' in x + 1", "x >= 0 and x <= 100"], null),
            (["explain", "goals.agni:2"], ["Goal: requires x >= 0 and x <= 100", "Known: nothing yet", "Verdict: no caller yet", "Reason:"], "Breaking input:"),
            (["explain", "goals.agni:29"], ["Goal: '.round()' in x.round()", "must produce a value that fits in Int"], "RoundToInt"),
            (["explain", "range.agni:5"], ["Goal: ensures result < 11", "p is a Parts (value >= 1 and value <= 12)", "n >= 0", "Verdict: Broken"], "Known: nothing yet"),
            (["verify", "match.agni", "--no-cache"], ["ensures match n {\n              0 => result == 0\n              _ => result == n\n          }"], null),
            (["explain", "range-fit.agni:4"], ["Verdict: Broken", "Breaking input: main()"], null),
        ];

        foreach (var row in rows)
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, row.Args).ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, string.Join(' ', row.Args) + " " + result.Error);
            foreach (string expected in row.Expected)
            {
                Check.Contains(expected, result.Output);
            }

            if (row.Absent is { } absent)
            {
                Check.DoesNotContain(absent, result.Output);
            }
        }

        Check.SameItems(["goals.agni", "match.agni", "range-fit.agni", "range.agni"], kit.FileNames());
    }

    [Test]
    private static async Task Explain_by_verify_id(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("explain-id");
        await kit.WriteAsync("goals.agni", await ReadGoalsAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult verified = await kit.AgniAsync(cancellationToken, "verify", "goals.agni", "--json").ConfigureAwait(false);
        Check.Equal(1, verified.ExitCode, "verify finds the broken promise. " + verified.Error);
        using JsonDocument report = JsonDocument.Parse(verified.Output);
        (string Group, int Index, bool Qualified, int MatchCount)[] rows =
        [
            ("promises", 1, true, 4),
            ("promises", 3, false, 2),
            ("arithmetic", 1, true, 3),
        ];

        foreach (var row in rows)
        {
            JsonElement original = report.RootElement.GetProperty(row.Group)[row.Index];
            string id = original.GetProperty("id").GetString()!;
            string subject = row.Qualified ? "goals.agni:" + id : id;
            ProcessResult result = await kit.AgniAsync(cancellationToken, "explain", subject, "--json").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, subject + " " + result.Error);
            using JsonDocument explained = JsonDocument.Parse(result.Output);
            JsonElement goals = explained.RootElement.GetProperty("goals");
            Check.Equal(row.MatchCount, goals.GetArrayLength(), subject + " matches");
            Check.True(goals.EnumerateArray().All(goal => goal.GetProperty("id").GetString() == id), "only matching ids");
            JsonElement match = goals.EnumerateArray().Single(goal =>
                goal.GetProperty("line").GetInt32() == original.GetProperty("line").GetInt32()
                && goal.GetProperty("column").GetInt32() == original.GetProperty("column").GetInt32());
            Check.Equal(original.GetProperty("verdict").GetString(), match.GetProperty("verdict").GetString(), subject + " verdict");
            Check.Equal(original.GetProperty("reason").GetString(), match.GetProperty("reason").GetString(), subject + " reason");
            if (original.TryGetProperty("counterexample", out JsonElement counterexample))
            {
                Check.Equal(counterexample.GetRawText(), match.GetProperty("counterexample").GetRawText(), subject + " counterexample");
            }
        }
    }

    [Test]
    private static async Task Explain_usage_errors(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("explain-usage");
        await kit.WriteAsync("goals.agni", await ReadGoalsAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        (string[] Args, string[] Expected)[] rows =
        [
            (["goals.agni:4"], ["AGNI3451", "nearest lines", "line 3: keep"]),
            (["goals.agni:missing"], ["AGNI3451", "missing", "keep"]),
            (["goals.agni:0"], ["AGNI3450", "file.agni:12"]),
        ];

        foreach (var row in rows)
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, ["explain", .. row.Args]).ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, string.Join(' ', row.Args));
            Check.Equal(string.Empty, result.Output, "standard output");
            foreach (string expected in row.Expected)
            {
                Check.Contains(expected, result.Error);
            }
        }
    }
}
