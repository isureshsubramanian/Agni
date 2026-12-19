using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class Owner211And217Tests
{
    private const string RemainderProgram =
        "fn rem(a: Int, b: Int) -> Int {\n    return a % b\n}\n\n"
        + "fn main() {\n    let smallest = -9223372036854775807 - 1\n    print(\"{rem(smallest, -1)}\")\n    print(\"{rem(-7, -1)}\")\n    print(\"{smallest % -1}\")\n}\n";

    private const string DivideProgram =
        "fn div(a: Int, b: Int) -> Int {\n    return a / b\n}\n\n"
        + "fn main() {\n    let smallest = -9223372036854775807 - 1\n    print(\"{div(smallest, -1)}\")\n}\n";

    private const string DivideStop =
        "Agni stopped the program: whole-number overflow in -9223372036854775808 / -1 at core.agni:2:14";

    private const string SpreadAssert =
        "fn check(a: Int, b: Int) -> Int {\n    return a + b\n}\n\n"
        + "fn main() {\n    let total = 0\n    assert check(\n        -total,\n        2,\n    ) == 0 and " + "/" + "/ first part\n"
        + "        (total   +   1) > 5 " + "/" + "/ second part\n}\n";

    private const string SpreadMessage =
        "Agni stopped the program: assert failed in check(-total, 2) == 0 and (total + 1) > 5 at core.agni:7:5";

    [Test]
    private static Task Smallest_integer_remainder_is_zero_in_both_execution_modes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("interpreted", Interpreted_smallest_remainder_by_minus_one_is_zero),
                ("compiled", Compiled_smallest_remainder_by_minus_one_is_zero),
            ],
            cancellationToken);

    private static async Task Interpreted_smallest_remainder_by_minus_one_is_zero(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(RemainderProgram, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal("0\n0\n0\n", run.Output, "D-211: the remainder fits, so it is 0");
    }

    private static async Task Compiled_smallest_remainder_by_minus_one_is_zero(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("d211-remainder");
        ProcessResult run = await kit.CompileAndRunAsync(RemainderProgram, "core.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("0\n0\n0\n", run.Output, "D-211: the remainder fits, so it is 0");
    }

    [Test]
    private static Task Smallest_integer_division_overflows_in_both_execution_modes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("interpreted", Interpreted_smallest_divided_by_minus_one_still_stops),
                ("compiled", Compiled_smallest_divided_by_minus_one_still_stops),
            ],
            cancellationToken);

    private static async Task Interpreted_smallest_divided_by_minus_one_still_stops(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(DivideProgram, cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(run, DivideStop);
    }

    private static async Task Compiled_smallest_divided_by_minus_one_still_stops(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("d211-divide");
        ProcessResult run = await kit.CompileAndRunAsync(DivideProgram, "core.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "exit code");
        Check.Equal(DivideStop + "\n", run.Error, "standard error");
    }

    [Test]
    private static Task Assert_messages_normalize_source_spacing_and_preserve_literals(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("interpreted spacing", Interpreted_assert_message_uses_standard_spacing_without_comments),
                ("compiled spacing", Compiled_assert_message_uses_standard_spacing_without_comments),
                ("literal spaces", Assert_message_keeps_text_exactly),
            ],
            cancellationToken);

    private static async Task Interpreted_assert_message_uses_standard_spacing_without_comments(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(SpreadAssert, cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(run, SpreadMessage);
    }

    private static async Task Compiled_assert_message_uses_standard_spacing_without_comments(CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open("d217-assert-spacing");
        ProcessResult run = await kit.CompileAndRunAsync(SpreadAssert, "core.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "exit code");
        Check.Equal(SpreadMessage + "\n", run.Error, "standard error");
    }

    private static async Task Assert_message_keeps_text_exactly(CancellationToken cancellationToken)
    {
        CoreKit.Run run = await CoreKit.RunAsync(
            "fn main() {\n    let name = \"a  b\"\n    assert name == \"x\" or name != \"a  b\"\n}\n",
            cancellationToken).ConfigureAwait(false);
        CoreKit.StoppedWith(run, "Agni stopped the program: assert failed in name == \"x\" or name != \"a  b\" at core.agni:3:5");
    }
}
