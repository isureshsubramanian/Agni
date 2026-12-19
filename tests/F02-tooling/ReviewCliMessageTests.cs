using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class ReviewCliMessageTests
{
    [Test]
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

    [Test]
    private static async Task Fmt_check_json_carries_the_format_version(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-fmt-version");
        await kit.WriteAsync("ok.agni", "fn main() {\n    print(\"ok\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "fmt", "--check", "--json", "ok.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal(1, doc.RootElement.GetProperty("formatVersion").GetInt32(), "formatVersion");
    }

    [Test]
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

    [Test]
    private static async Task Run_of_many_prefix_operators_ends_cleanly(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("review-prefixes");
        string nots = string.Concat(Enumerable.Repeat("not ", 5000));
        await kit.WriteAsync("p.agni", "fn main() {\n    let x = " + nots + "true\n    print(\"{x}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "run", "p.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains("AGNI1109", result.Error);
    }
}
