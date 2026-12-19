using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Emit;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class BehaviourRunTests
{
    [Test]
    private static Task Execution_modes_and_checks_reached_by_calls(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("compiled and interpreted behavior", Compiled_and_interpreted_behavior),
                ("checks reached through public calls", ReachedChecksTests.Checks_reached_through_public_calls),
            ],
            cancellationToken);

    private static async Task Compiled_and_interpreted_behavior(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output, int ExitCode, string? Error)[] programs =
        [
            (
                "Shift right by a negative count stops compiled and interpreted",
                "behshiftright",
                "fn main() {\n    let m = -1\n    print(\"{-16 >> 2} {-1 >> 63}\")\n    let x = -16 >> m\n    print(\"{x}\")\n}\n",
                "-4 -1\n",
                70,
                "Agni stopped the program: shift count out of range in -16 >> -1 at behshiftright.agni:4:17"),
            (
                "Shift by 64 is out of range",
                "behshift64",
                "fn count() -> Int {\n    return 64\n}\n\nfn main() {\n    var x = 5\n    x = x >> count()\n    print(\"{x}\")\n}\n",
                string.Empty,
                70,
                "Agni stopped the program: shift count out of range in 5 >> 64 at behshift64.agni:7:11"),
            (
                "Negative exit code stops compiled and interpreted",
                "behexitneg",
                "fn code() -> Int {\n    return -1\n}\n\nfn main() -> Int {\n    return code()\n}\n",
                string.Empty,
                70,
                "Agni stopped the program: exit code out of range in main returned -1 at behexitneg.agni:5:4"),
            (
                "Values print the same compiled and interpreted",
                "behtext",
                "fn main() {\n    print(\"{0.0001} {0.00001} {10000000000000000.0} {100000000000000000.0} {1.0e15} {123456.789}\")\n"
                        + "    print(\"{0.0 / 0.0} {1.0 / 0.0} {-1.0 / 0.0} {-0.0} {0.1 + 0.2} {5.0e-324} {1.7976931348623157e308}\")\n"
                        + "    print(\"{true} {false} {1 < 2} {-9223372036854775807 - 1}\")\n}\n",
                "0.0001 1.0e-5 10000000000000000.0 1.0e17 1000000000000000.0 123456.789\n"
                        + "NaN Infinity -Infinity -0.0 0.30000000000000004 5.0e-324 1.7976931348623157e308\n"
                        + "true false true -9223372036854775808\n",
                0,
                null),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => BehaviourKit.SameAsInterpreterAsync(row.Name, row.Source, row.Output, row.ExitCode, row.Error, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Exit codes 0 and 255 are kept",
                static cancellationToken =>
                    Task.WhenAll(
                    BehaviourKit.SameAsInterpreterAsync("behexit255", "fn main() -> Int {\n    return 255\n}\n", string.Empty, 255, null, cancellationToken),
                    BehaviourKit.SameAsInterpreterAsync("behexit0", "fn main() -> Int {\n    print(\"ok\")\n    return 0\n}\n", "ok\n", 0, null, cancellationToken))),
            (
                "The writer accepts byte parameters and results",
                static async cancellationToken =>
                {
                    using WriterKit kit = await WriterKit.OpenAsync("bytesig", cancellationToken).ConfigureAwait(false);
                    ClassWriter type = kit.NewProgram("bytes").DefineStaticClass(string.Empty, "Program");
                    MethodWriter echo = type.DefineMethod("echo", ClrType.AgniByte, [new NamedParameter("b", ClrType.AgniByte)]);
                    echo.LoadArgument(0);
                    echo.Return();
                    Check.Equal(ClrType.AgniByte, echo.ReturnType, "the result type is Byte");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output, int ExitCode, string? Error)[] programs =
        [
            (
                "Round stop is the same compiled and interpreted",
                "behround",
                "fn main() {\n    print(\"{2.5.round()} {(-2.5).round()}\")\n    let huge = 1.0e300\n    let n = huge.round()\n    print(\"{n}\")\n}\n",
                "3 -3\n",
                70,
                "Agni stopped the program: decimal does not fit in a whole number in (1.0e300).round() at behround.agni:4:18"),
            (
                "Assert stop is the same compiled and interpreted",
                "behassert",
                "fn main() {\n    let total = 0\n    print(\"start\")\n    assert total > 0\n    print(\"never\")\n}\n",
                "start\n",
                70,
                "Agni stopped the program: assert failed in total > 0 at behassert.agni:4:5"),
            (
                "Shift left past 63 stops compiled and interpreted",
                "behshiftleft",
                "fn main() {\n    let n = 70\n    print(\"{1 << 63} {1 << 0}\")\n    let x = 1 << n\n    print(\"{x}\")\n}\n",
                "-9223372036854775808 1\n",
                70,
                "Agni stopped the program: shift count out of range in 1 << 70 at behshiftleft.agni:4:15"),
            (
                "Exit code above 255 stops compiled and interpreted",
                "behexit300",
                "fn main() -> Int {\n    print(\"done\")\n    return 300\n}\n",
                "done\n",
                70,
                "Agni stopped the program: exit code out of range in main returned 300 at behexit300.agni:1:4"),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => BehaviourKit.SameAsInterpreterAsync(row.Name, row.Source, row.Output, row.ExitCode, row.Error, token),
            cancellationToken).ConfigureAwait(false);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Functions that take and give a byte compile and run",
                static async cancellationToken =>
                {
                    string source = "fn same(b: Byte) -> Byte {\n    return b\n}\n\n"
                        + "fn larger(a: Byte, b: Byte) -> Byte {\n    let first = same(a)\n    if first > b {\n        return first\n    }\n    return b\n}\n\n"
                        + "fn show(b: Byte) -> Text {\n    let c = larger(b, b)\n    return \"{c} {c.to_int() + 1} {c == b} {c >= b}\"\n}\n\n"
                        + "fn main() {\n    print(\"ok\")\n}\n";
                    Check.Equal("200 201 true true", await BehaviourKit.CallCompiledAsync("behbyte", source, "show", [(byte)200], cancellationToken).ConfigureAwait(false), "compiled show(200)");
                    Check.Equal("200 201 true true", await BehaviourKit.CallInterpretedAsync(source, "show", [(byte)200], cancellationToken).ConfigureAwait(false), "interpreted show(200)");
                    Check.Equal((byte)250, await BehaviourKit.CallCompiledAsync("behbyte2", source, "larger", [(byte)7, (byte)250], cancellationToken).ConfigureAwait(false), "compiled larger(7, 250)");
                    Check.Equal((byte)250, await BehaviourKit.CallInterpretedAsync(source, "larger", [(byte)250, (byte)7], cancellationToken).ConfigureAwait(false), "interpreted larger(250, 7)");
                    await BehaviourKit.SameAsInterpreterAsync("behbyte3", source, "ok\n", 0, null, cancellationToken).ConfigureAwait(false);
                }),
            (
                "The class is named after the file with no namespace",
                static async cancellationToken =>
                {
                    using CodeGenKit kit = CodeGenKit.Open("behclass");
                    ProgramFiles files = await kit
                        .CompileOrFailAsync("fn total() -> Int {\n    return 3\n}\n\nfn main() {\n    print(\"{total()}\")\n}\n", "orders.agni", cancellationToken)
                        .ConfigureAwait(false);
                    byte[] bytes = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
                    using var image = new PEReader(ImmutableArray.Create(bytes));
                    MetadataReader reader = image.GetMetadataReader();
                    string[] types = [.. reader.TypeDefinitions
                        .Select(reader.GetTypeDefinition)
                        .Select(t => (reader.GetString(t.Namespace) + "|" + reader.GetString(t.Name)))
                        .Order(StringComparer.Ordinal)];
                    Check.Equal("|<Module>,|orders", string.Join(",", types), "the classes in the program (D-162)");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
