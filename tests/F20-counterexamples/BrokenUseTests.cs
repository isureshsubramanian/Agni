using System.Text.Json;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Replayed;

internal static class BrokenUseTests
{
    [Test]
    private static Task Verify_exit_code_cases(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text and unchanged source", Verify_reports_exit_and_preserves_source),
                ("JSON verdict", Json_reports_the_verdict_and_exit_code),
                ("not sure", Not_sure_exits_zero),
            ],
            cancellationToken);

    private static async Task Verify_reports_exit_and_preserves_source(CancellationToken cancellationToken)
    {
        (string Label, string Options, bool Broken, bool Twice, bool Crlf)[] cases =
        [
            ("broken", "", true, false, false),
            ("proved", "", false, false, false),
            ("compiled", "--compiled", true, false, false),
            ("plain CRLF", "", true, false, true),
            ("compiled CRLF", "--compiled", true, false, true),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunAsync(row.Options, row.Broken, row.Twice, row.Crlf, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    [Test]
    private static async Task Saving_a_counterexample_respects_existing_source(CancellationToken cancellationToken)
    {
        (string Label, string Options, bool Broken, bool Twice, bool Crlf)[] cases =
        [
            ("add a test", "--save", true, false, false),
            ("save twice", "--save", true, true, false),
            ("CRLF", "--save", true, false, true),
            ("proved", "--save", false, false, false),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunAsync(row.Options, row.Broken, row.Twice, row.Crlf, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Json_reports_the_verdict_and_exit_code(CancellationToken cancellationToken)
    {
        (string Label, string Options, bool Broken, bool Twice, bool Crlf)[] cases =
        [
            ("plain", "--json", true, false, false),
            ("compiled", "--json --compiled", true, false, false),
            ("saved", "--json --save", true, false, false),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RunAsync(row.Options, row.Broken, row.Twice, row.Crlf, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task Not_sure_exits_zero(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("not-sure-use");
        await kit.WriteAsync("case.agni", "fn count(n: Int) -> Int\n    requires n >= 0 and n <= 100\n    ensures result == n\n{\n    var i = 0\n    while i < n {\n        i += 1\n    }\n    return i\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "case.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Output + result.Error);
        Check.Contains("not sure", result.Output);
    }

    private static async Task RunAsync(string options, bool broken, bool twice, bool crlf, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("broken-use");
        string source = "fn less(n: Int) -> Int\n    requires n > 0 and n < 100\n    ensures result " + (broken ? ">" : "<") + " n\n{\n    return n - 1\n}\n";
        if (crlf)
        {
            source = source.ReplaceLineEndings("\r\n");
        }

        string path = await kit.WriteAsync("case.agni", source, cancellationToken).ConfigureAwait(false);
        string[] flags = options.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ProcessResult result = await kit.AgniAsync(cancellationToken, ["verify", "case.agni", .. flags]).ConfigureAwait(false);
        Check.Equal(broken ? 1 : 0, result.ExitCode, result.Output + result.Error);
        if (options.Contains("--json", StringComparison.Ordinal))
        {
            using JsonDocument json = JsonDocument.Parse(result.Output);
            Check.Equal(broken ? 1 : 0, json.RootElement.GetProperty("exitCode").GetInt32(), "json exit");
            Check.Equal(broken ? "Broken" : "Proved", json.RootElement.GetProperty("promises")[1].GetProperty("verdict").GetString(), "json verdict");
        }

        string written = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (broken && options.Contains("--save", StringComparison.Ordinal))
        {
            Check.Contains("verify failing input", written);
            Check.Equal(2, written.Split("test \"", StringSplitOptions.None).Length, "one test");
            if (crlf)
            {
                Check.True(!written.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n'), "CRLF retained");
            }

            if (twice)
            {
                ProcessResult again = await kit.AgniAsync(cancellationToken, ["verify", "case.agni", .. flags]).ConfigureAwait(false);
                Check.Equal(1, again.ExitCode, again.Output + again.Error);
                Check.Equal(written, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), "no duplicate");
            }

            ProcessResult test = await kit.AgniAsync(cancellationToken, "test", "case.agni").ConfigureAwait(false);
            Check.Equal(1, test.ExitCode, test.Output + test.Error);
            Check.Contains("less broke its promise", test.Output + test.Error);
        }
        else
        {
            Check.Equal(source, written, "source unchanged");
        }
    }
}
