using Agni.Tests.InLanguageTests;
using Agni.TestRunner;
using static Agni.Tests.Promises.PromiseKit;

namespace Agni.Tests.Promises;

internal static class GenericPromiseTests
{
    [Test(Smoke = true)]
    private static Task A_generic_function_with_ensures_runs_the_same_both_ways(CancellationToken cancellationToken) =>
        RunsAsync(
            "generic-ensures",
            "fn ident<T>(x: T) -> T\n    ensures true\n{\n    return x\n}\n\n"
            + "fn first<T>(xs: List<T>) -> T\n    requires xs.length > 0\n    ensures true\n{\n    return xs[0]\n}\n\n"
            + "fn main() {\n    print(\"{ident(3)} {ident(\"a\")} {first([4, 5])} {first([\"b\"])}\")\n}\n",
            "3 a 4 b\n",
            cancellationToken);

    [Test]
    private static async Task A_generic_function_with_ensures_runs_in_the_compiled_agni_test(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generic-ensures-test");
        await File.WriteAllTextAsync(
            Path.Combine(kit.Folder, "g.agni"),
            "fn ident<T>(x: T) -> T\n    ensures true\n{\n    return x\n}\n\ntest \"keeps it\" {\n    assert ident(3) == 3\n    assert ident(\"a\") == \"a\"\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "g.agni").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "exit code: " + result.Output + result.Error);
        Check.Contains("PASS  keeps it", result.Output);
    }

    [Test]
    private static async Task A_broken_promise_of_a_generic_function_stops_the_compiled_program(CancellationToken cancellationToken)
    {
        using TestKit kit = TestKit.Open("generic-ensures-broken");
        await File.WriteAllTextAsync(
            Path.Combine(kit.Folder, "g.agni"),
            "fn pick<T>(a: T, b: T) -> T\n    ensures false\n{\n    return a\n}\n\ntest \"breaks\" {\n    let _ = pick(1, 2)\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "test", "g.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, "exit code");
        Check.Contains("pick broke its promise ensures false", result.Output);
    }
}
