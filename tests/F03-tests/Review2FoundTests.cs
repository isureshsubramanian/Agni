using System.Text.Json;
using Agni.TestRunner;

namespace Agni.Tests.InLanguageTests;

internal static class Review2FoundTests
{
    [Test(FullGate = true)]
    private static async Task Host_tracing_does_not_fail_a_passing_test(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("host-tracing");
        await kit.CopySampleAsync("test-library.agni", cancellationToken).ConfigureAwait(false);
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["DOTNET_HOST_TRACE"] = "1",
            ["DOTNET_HOST_TRACE_VERBOSITY"] = "3",
            ["DOTNET_HOST_TRACEFILE"] = null,
        };

        ProcessResult result = await kit.AgniWithAsync(environment, cancellationToken,
            "test", "test-library.agni", "squares two").ConfigureAwait(false);

        Check.Contains("Tracing enabled", result.Error);
        Check.Equal(0, result.ExitCode, "exit code with .NET host tracing enabled");
        Check.Contains("PASS  squares two", result.Output);
        Check.Contains("Result: 1 passed, 0 failed, 1 total", result.Output);
    }

    [Test(FullGate = true)]
    private static async Task D184_json_report_of_a_test_that_prints_a_lot_is_valid_json(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review2-chatty");
        await kit.CopySampleAsync("review2-chatty.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "review2-chatty.agni", "--json").ConfigureAwait(false);
        Check.True(!result.Error.Contains("Unhandled exception", StringComparison.Ordinal), "agni crashed:\n" + result.Error[..Math.Min(400, result.Error.Length)]);
        Check.Equal(0, result.ExitCode, "exit code");
        using JsonDocument doc = JsonDocument.Parse(result.Output);
        Check.Equal("passed", doc.RootElement.GetProperty("status").GetString(), "status");
    }

    [Test(FullGate = true)]
    private static async Task D181_the_stop_message_of_a_failing_test_starts_on_its_own_line(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("review2-partial");
        await kit.CopySampleAsync("review2-partial-line.agni", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "review2-partial-line.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Equal(
            "FAIL  partial line  (# ms)\n"
            + "      partial\n"
            + "      Agni stopped the program: assert failed in 1 == 2 at review2-partial-line.agni:7:5\n"
            + "Result: 0 passed, 1 failed, 1 total in # s\n",
            TestKit.WithoutTimes(result.Output),
            "report");
    }
}
