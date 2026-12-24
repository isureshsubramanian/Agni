using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Contracts;

internal static class ApprovalRepairTests
{
    private const string FileName = "a.agni";
    private const string Source = "fn total() -> Int\n    ensures result >= 0\n{\n    return 5\n}\n";
    private const string Main = "fn main() {\n    print(\"one\")\n}\n";

    internal static async Task Approval_repairs(CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (string row in new[] { "renew yes", "reverse yes", "obsolete no", "foreign file", "orphan edit", "member description", "failing yes" })
        {
            try
            {
                await CheckRowAsync(row, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                failures.Add($"{row}: {failure.Message}");
            }
        }

        Check.Equal(0, failures.Count, string.Join("\n", failures));
    }

    private static async Task CheckRowAsync(string row, CancellationToken token)
    {
        using CliKit kit = CliKit.Open("approval-repair");
        Task<ProcessResult> Run(string command, params string[] options) => kit.AgniAsync(token, [command, FileName, .. options]);
        Task Write(string text) => kit.WriteAsync(FileName, text, token);
        await Write(Source + Main).ConfigureAwait(false);
        if (row is "renew yes" or "reverse yes" or "obsolete no" or "failing yes")
        {
            string id = await Examples.ExamplesKit.FullIdAsync(kit, FileName, "total-1", token).ConfigureAwait(false);
            bool no = row == "obsolete no";
            ProcessResult saved = await Run("contracts", "--answer", id + (no ? "=no" : "=yes")).ConfigureAwait(false);
            Check.Equal(no ? 1 : 0, saved.ExitCode, saved.Error + saved.Output);
            string text = await File.ReadAllTextAsync(Path.Combine(kit.Folder, FileName), token).ConfigureAwait(false);
            switch (row)
            {
                case "renew yes":
                    await Write(text.Replace("== 5", "== 6", StringComparison.Ordinal)).ConfigureAwait(false);
                    Check.Contains("AGNI3040", (await Run("check").ConfigureAwait(false)).Error);
                    Check.Contains("changed approved example", (await Run("contracts", "--approve").ConfigureAwait(false)).Output);
                    Check.Equal(0, (await Run("check").ConfigureAwait(false)).ExitCode);
                    break;
                case "reverse yes":
                    await Run("contracts", "--answer", id + "=no").ConfigureAwait(false);
                    Check.True(!(await File.ReadAllTextAsync(Path.Combine(kit.Folder, FileName), token).ConfigureAwait(false))
                        .Contains("approved example", StringComparison.Ordinal), "the rejected test should be removed");
                    Check.Contains("AGNI3048", (await Run("check").ConfigureAwait(false)).Error);
                    break;
                case "obsolete no":
                    await Write(Main).ConfigureAwait(false);
                    Check.Contains("AGNI3048", (await Run("check").ConfigureAwait(false)).Error);
                    Check.Contains("removed rejected example", (await Run("contracts", "--approve").ConfigureAwait(false)).Output);
                    Check.True(!(await Run("check").ConfigureAwait(false)).Error.Contains("AGNI3048", StringComparison.Ordinal),
                        "the obsolete rejection should be removed");
                    break;
                case "failing yes":
                    await Write(text.Replace("return 5", "return 6", StringComparison.Ordinal)).ConfigureAwait(false);
                    Check.Equal(0, (await Run("check").ConfigureAwait(false)).ExitCode);
                    ProcessResult approval = await Run("contracts", "--approve").ConfigureAwait(false);
                    Check.Equal(0, approval.ExitCode, approval.Error);
                    Check.Contains("no longer holds", approval.Output);
                    Check.Contains("approved result 5, now 6", approval.Output);
                    Check.Equal(1, (await Run("test").ConfigureAwait(false)).ExitCode);
                    break;
            }

            return;
        }

        if (row == "member description")
        {
            const string iface = "pub interface Shape {\n    {0} Gives its area.\n    fn area() -> Int\n}\n";
            string text = iface.Replace("{0}", new string('/', 2), StringComparison.Ordinal);
            await Write(text + Main).ConfigureAwait(false);
            Check.Equal(0, (await Run("contracts", "--approve").ConfigureAwait(false)).ExitCode);
            await Write(text.Replace("Gives its area.", "Returns the area.", StringComparison.Ordinal) + Main).ConfigureAwait(false);
            Check.Contains("approved description of Shape.area", (await Run("check").ConfigureAwait(false)).Error);
            Check.Contains("was 'Gives its area.', now 'Returns the area.'", (await Run("contracts", "--approve").ConfigureAwait(false)).Output);
            Check.Equal(0, (await Run("check").ConfigureAwait(false)).ExitCode);
            return;
        }

        await kit.WriteAsync("other.baseline.json", row == "foreign file" ? """{"tool":"bench"}""" : "{}", token).ConfigureAwait(false);
        if (row == "foreign file")
        {
            ProcessResult check = await Run("check").ConfigureAwait(false);
            Check.Equal(0, check.ExitCode, check.Error);
            return;
        }

        ProcessResult edit = await Run("edit", "insert-function", "--after", "main", "--text", "fn added() {}").ConfigureAwait(false);
        Check.Contains("AGNI3047", edit.Error);
        Check.True(!edit.Error.Contains("--approve", StringComparison.Ordinal), edit.Error);
    }
}
