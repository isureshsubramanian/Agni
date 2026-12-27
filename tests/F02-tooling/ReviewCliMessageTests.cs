using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class ReviewCliMessageTests
{
    [Test(FullGate = true)]
    private static Task Wrong_input_kind_usage_errors(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("folder named like an agni file is a usage error", A_folder_named_like_an_agni_file_is_a_usage_error),
                ("ordinary folder is a usage error", static async token =>
                {
                    using CliKit kit = CliKit.Open("review-folder");
                    ProcessResult result = await kit.AgniAsync(token, "run", ".").ConfigureAwait(false);
                    Check.Equal(2, result.ExitCode, "run exit code");
                    Check.Contains("'.' is a folder, not a file.", result.Error);
                }),
                ("uppercase extension is recognized on Windows", static async token =>
                {
                    using CliKit kit = CliKit.Open("review-extension");
                    await kit.WriteAsync("main.AGNI", "fn main() {}\n", token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "check", "main.AGNI").ConfigureAwait(false);
                    Check.Equal(OperatingSystem.IsWindows() ? 0 : 2, result.ExitCode, result.Error);
                }),
                ("build and test refuse a file named like a dotnet library", Build_and_test_refuse_a_file_named_like_a_dotnet_library),
                ("a file name no program can have", static async token =>
                {
                    using CliKit kit = CliKit.Open("review-file-name");
                    await kit.WriteAsync("a;b.agni", new string('/', 2) + " Gives n.\npub fn same(n: Int) -> Int\n    ensures result == 1\n{\n    return n\n}\n\nfn main() {}\n", token).ConfigureAwait(false);
                    ProcessResult build = await kit.AgniAsync(token, "build", "a;b.agni").ConfigureAwait(false);
                    Check.Equal(1, build.ExitCode, "build exit code");
                    Check.Contains("A program cannot be named 'a;b'", build.Error);
                    ProcessResult verify = await kit.AgniAsync(token, "verify", "a;b.agni", "--compiled").ConfigureAwait(false);
                    Check.Equal(1, verify.ExitCode, "verify exit code");
                    Check.Contains("1 broken", verify.Output);
                }),
                ("run of a file named like a dotnet library does not crash", ReviewFoundTests.Run_of_a_file_named_like_a_dotnet_library_does_not_crash),
            ],
            cancellationToken);

    private static async Task A_folder_named_like_an_agni_file_is_a_usage_error(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-folder-agni");
        Directory.CreateDirectory(Path.Combine(kit.Folder, "x.agni"));
        foreach (string command in new[] { "run", "check", "build", "fmt", "test" })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command, "x.agni").ConfigureAwait(false);
            Check.Equal(2, result.ExitCode, command + " exit code");
            Check.Contains("'x.agni' is a folder, not a file.", result.Error);
            Check.DoesNotContain("not built yet", result.Error);
        }
    }

    internal static async Task Fmt_check_json_carries_the_format_version(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-fmt-version");
        await kit.WriteAsync("ok.agni", "fn main() {\n    print(\"ok\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "--json", "ok.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal(1, doc.RootElement.GetProperty("formatVersion").GetInt32(), "formatVersion");
        Check.True(!doc.RootElement.TryGetProperty("firstDifference", out _), "unchanged file has no difference");
    }

    private static async Task Build_and_test_refuse_a_file_named_like_a_dotnet_library(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "mscorlib", "netstandard", "System.Runtime", "system" })
        {
            using CliKit kit = CliKit.Open("review-clash-" + name.Replace('.', '-'));
            await kit.WriteAsync(name + ".agni", "fn main() {\n    print(\"ok\")\n}\n\ntest \"prints\" {\n    assert true\n}\n", cancellationToken).ConfigureAwait(false);
            ProcessResult build = await kit.AgniAsync(cancellationToken, "build", name + ".agni").ConfigureAwait(false);
            Check.Equal(1, build.ExitCode, name + " build exit code");
            Check.Contains("A program cannot be named like the .NET library", build.Error);
            Check.Contains("Rename the file.", build.Error);
            Check.True(!Directory.Exists(Path.Combine(kit.Folder, "bin")), "nothing built for " + name);
            ProcessResult test = await kit.AgniAsync(cancellationToken, "test", name + ".agni").ConfigureAwait(false);
            Check.Equal(1, test.ExitCode, name + " test exit code");
            Check.Contains("A program cannot be named like the .NET library", test.Error + test.Output);
        }
    }

    internal static async Task Run_of_many_prefix_operators_ends_cleanly(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-prefixes");
        string nots = string.Concat(Enumerable.Repeat("not ", 5000));
        await kit.WriteAsync("p.agni", "fn main() {\n    let x = " + nots + "true\n    print(\"{x}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "p.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Error);
        Check.Equal("true\n", result.Output.ReplaceLineEndings("\n"), "5000 'not' in a row give back the same value (D-206)");
    }

    internal static async Task D206_a_ten_thousand_term_sum_and_a_two_thousand_branch_else_if_compile_and_run(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-long-chains");
        string sum = "fn main() {\n    let x = " + string.Join(" + ", Enumerable.Range(1, 10_000)) + "\n    print(\"{x}\")\n}\n";
        await kit.WriteAsync("sum.agni", sum, cancellationToken).ConfigureAwait(false);
        ProcessResult summed = await kit.AgniAsync(cancellationToken, "run", "sum.agni").ConfigureAwait(false);
        Check.Equal(0, summed.ExitCode, "sum exit code: " + summed.Error);
        Check.Equal("50005000\n", summed.Output.ReplaceLineEndings("\n"), "the sum of 1 to 10000");

        var chain = new System.Text.StringBuilder("fn pick(x: Int) -> Int {\n    if x == 0 {\n        return 0\n    }");
        for (int i = 1; i < 2000; i++)
        {
            chain.Append(" else if x == ").Append(i).Append(" {\n        return ").Append(i * 2).Append("\n    }");
        }

        chain.Append(" else {\n        return -1\n    }\n}\n\nfn main() {\n    print(\"{pick(1999)} {pick(7)} {pick(5000)}\")\n}\n");
        await kit.WriteAsync("branches.agni", chain.ToString(), cancellationToken).ConfigureAwait(false);
        ProcessResult picked = await kit.AgniAsync(cancellationToken, "run", "branches.agni").ConfigureAwait(false);
        Check.Equal(0, picked.ExitCode, "else-if exit code: " + picked.Error);
        Check.Equal("3998 14 -1\n", picked.Output.ReplaceLineEndings("\n"), "the 2000-branch 'else if' picks the right branch");
        ProcessResult formatted = await kit.AgniAsync(cancellationToken, "fmt", "--check", "branches.agni").ConfigureAwait(false);
        Check.Equal(0, formatted.ExitCode, "the formatter handles the long chain: " + formatted.Error + formatted.Output);
    }
}
