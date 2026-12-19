using Agni.Obligations;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Replayed.CounterexampleKit;

namespace Agni.Tests.Replayed;

internal static class TestBlockBrokenTests
{
    private const string Guarded = "fn g(x: Int) -> Int\n    requires x >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(1)}\")\n}\n\n";

    [Test]
    private static async Task A_test_block_that_breaks_a_requires_is_broken_and_named_by_the_test(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Guarded + "test \"uses g\" {\n    let y = g(-1)\n    assert y == -1\n}\n", cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = ProvedKit.Promise(report, "g", "requires x >= 0");
        Check.True(verdict.IsBroken, "the requires is Broken: " + verdict.Reason);
        Counterexample found = verdict.Counterexample!;
        Check.Equal("uses g", found.Test, "the test that breaks it");
        Check.Equal("test \"uses g\"", found.Function, "named by the test");
        Check.Equal(0, found.Inputs.Count, "a test block takes no inputs");
        Check.Equal("Agni stopped the program: the caller broke the promise requires x >= 0 of g at f20.agni:12:13", found.Stop, "the stop seen when the test was run");
        Check.Contains("the call on line 12, column 13 in test \"uses g\" fails when the test is run", verdict.Reason);
    }

    [Test]
    private static async Task A_test_block_that_stops_earlier_for_another_reason_is_not_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(Guarded + "fn boom(n: Int) -> Int {\n    return n * n * n\n}\n\ntest \"uses g\" {\n    let z = boom(3_000_000)\n    let y = g(-1)\n    assert y == z\n}\n", cancellationToken).ConfigureAwait(false);
        NotSure(report, "g", "requires x >= 0", "the test was run and it stopped for another reason");
    }

    [Test]
    private static async Task A_test_block_that_meets_the_requires_when_run_is_not_broken(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            Guarded + "fn twist(n: Int) -> Int {\n    return n * n - 3\n}\n\ntest \"uses g\" {\n    let y = g(twist(4))\n    assert y == 13\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "g", "requires x >= 0", "the test was run and it finished without breaking it, so it is not reported as broken");
    }

    [Test]
    private static async Task A_test_block_that_calls_dotnet_is_not_run(CancellationToken cancellationToken)
    {
        VerificationReport report = await VerifyAsync(
            "foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n" + Guarded + "test \"uses g\" {\n    let y = g(-1 - Abs(-3))\n    assert y == -4\n}\n",
            cancellationToken).ConfigureAwait(false);
        NotSure(report, "g", "requires x >= 0", "the test was not run, because it calls .NET");
    }

    [Test]
    private static async Task Verify_save_adds_nothing_for_a_broken_test_block_and_compiled_confirms_it(CancellationToken cancellationToken)
    {
        string source = Guarded + "test \"uses g\" {\n    let y = g(-1)\n    assert y == -1\n}\n";
        using CliKit kit = CliKit.Open("d270-test-block");
        await kit.WriteAsync("guard.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "guard.agni", "--save").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "Broken fails verify. " + result.Error);
        Check.Contains(
            "Broken    g  requires x >= 0\n          the call on line 12, column 13 in test \"uses g\" fails when the test is run\n          Agni stopped the program: the caller broke the promise requires x >= 0 of g at guard.agni:12:13\n",
            result.Output);
        Check.Contains("Compiled confirmation:", result.Output);
        Check.Equal(source, await File.ReadAllTextAsync(Path.Combine(kit.Folder, "guard.agni"), cancellationToken).ConfigureAwait(false), "the file is unchanged");
    }
}
