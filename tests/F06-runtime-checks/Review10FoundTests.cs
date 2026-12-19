using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class Review10FoundTests
{
    [Test(FullGate = true)]
    private static Task Foreign_small_integer_results_and_bounds(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("foreign small integer result binds as int", Foreign_small_integer_result_binds_as_int),
                ("small integer boundaries agree", Small_integer_boundaries_agree),
            ],
            cancellationToken);

    private static async Task Foreign_small_integer_result_binds_as_int(CancellationToken cancellationToken)
    {
        const string source = """
            foreign "System.Convert" {
                fn ToInt16(n: Int) -> Int
            }
            fn main() {
                print("{ToInt16(12)}")
            }
            """;
        await CodeGenKit.PrintsAsync("review10-short", source, "12\n", cancellationToken).ConfigureAwait(false);
    }
    private static async Task Small_integer_boundaries_agree(CancellationToken cancellationToken)
    {
        const string source = """
            foreign "System.Convert" {
                fn ToInt16(n: Int) -> Int
                fn ToSByte(n: Int) -> Int
                fn ToUInt16(n: Int) -> Int
                fn ToUInt32(n: Int) -> Int
            }
            fn main() {
                print("{ToInt16(-32768)} {ToInt16(32767)} {ToSByte(-128)} {ToUInt16(65535)} {ToUInt32(4294967295)}")
            }
            """;
        const string expected = "-32768 32767 -128 65535 4294967295\n";
        CoreKit.Run run = await Agni.Tests.Foreign.BindingKit.InterpretAsync(source, "review10-boundaries.agni", cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(run);
        Check.Equal(expected, run.Output);
        await CodeGenKit.PrintsAsync("review10-boundaries", source, expected, cancellationToken).ConfigureAwait(false);
    }

}
