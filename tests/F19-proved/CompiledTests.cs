using System.Reflection;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class CompiledTests
{
    private const string Program =
        "fn add_fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n    ensures result > amount\n{\n    return amount + 25\n}\n\n"
        + "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\n\n"
        + "fn scale(n: Int) -> Int\n    requires n >= -100 and n <= 100\n{\n    return -(n * 3 - 1)\n}\n\n"
        + "fn sum_to(n: Int) -> Int\n    requires n >= 0 and n <= 10\n{\n    var total = 0\n    for i in 0..n {\n        total += i\n    }\n    return total\n}\n\n";

    [Test(Smoke = true)]
    private static Task Compiled_arithmetic_runtime_checks(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("proved checks removed", Proved_overflow_checks_are_left_out_of_the_compiled_program),
                ("interpreter parity", Compiled_and_interpreted_arithmetic_agree_with_runtime_checks),
            ],
            cancellationToken);

    private static async Task Proved_overflow_checks_are_left_out_of_the_compiled_program(CancellationToken cancellationToken)
    {
        string source = Program + "fn main() {\n    print(\"{add_fee(5)} {add(1, 2)} {scale(4)} {sum_to(4)}\")\n}\n";
        Dictionary<string, int> checkedCalls = await CheckedArithmeticCallsAsync("f19checks", source, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, checkedCalls["add_fee"], "checked arithmetic calls in add_fee");
        Check.Equal(0, checkedCalls["scale"], "checked arithmetic calls in scale");
        Check.Equal(1, checkedCalls["add"], "the unproved addition in add keeps its check");
        Check.Equal(1, checkedCalls["sum_to"], "total += i inside the loop keeps its check; the loop counter's step is proved");
    }

    private static async Task Compiled_and_interpreted_arithmetic_agree_with_runtime_checks(CancellationToken cancellationToken)
    {
        string publicSource = Program.Replace("fn scale(", Examples.ExamplesKit.Intent("Scales a number.") + "pub fn scale(", StringComparison.Ordinal)
            + Examples.ExamplesKit.Intent("Adds a fee.") + "pub fn fee(amount: Int) -> Int\n    requires amount >= 0 and amount <= 1_000_000\n{\n    return amount * 2 + 25\n}\n\n"
            + "fn main() {\n    print(\"{add_fee(5)} {add(1, 2)} {scale(4)} {sum_to(4)} {fee(5)}\")\n}\n";
        string overflowingSource = Program
            + "fn main() {\n    print(\"{add_fee(5)} {scale(4)} {scale(-100)} {sum_to(10)}\")\n    print(\"{add(9_223_372_036_854_775_807, 1)}\")\n}\n";
        (string Label, string Name, string Source, string Output, int ExitCode, string? Stop,
            (string Function, int Count, string Message)[] CheckedCalls)[] cases =
        [
            ("public arithmetic", "d276same", publicSource, "30 3 -11 6 35\n", 0, null,
                [
                    ("add_fee", 0, "a function that is not pub still drops its proved check"),
                    ("scale", 0, "pub scale is entered only through its checked entry or from Agni, so its proved checks of *, - and negation are left out"),
                    ("fee", 0, "pub fee is entered only through its checked entry or from Agni, so both proved checks are left out"),
                ]),
            ("overflowing addition", "f19agree", overflowingSource, "30 -11 301 45\n", 70,
                "Agni stopped the program: whole-number overflow in 9223372036854775807 + 1 at f19agree.agni:9:14", []),
        ];
        foreach (var row in cases)
        {
            try
            {
                if (row.CheckedCalls.Length > 0)
                {
                    Dictionary<string, int> actual = await CheckedArithmeticCallsAsync("d276pub", row.Source, cancellationToken).ConfigureAwait(false);
                    foreach (var expected in row.CheckedCalls)
                    {
                        Check.Equal(expected.Count, actual[expected.Function], expected.Message);
                    }
                }

                await BehaviourKit.SameAsInterpreterAsync(row.Name, row.Source, row.Output, row.ExitCode, row.Stop, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }

    internal static Task<Dictionary<string, int>> CheckedArithmeticCallsAsync(string name, string source, CancellationToken cancellationToken) =>
        CountCallsAsync(name, source, static called => called.DeclaringType?.Name == "CheckedInt"
            && called.Name is "Add" or "Subtract" or "Multiply" or "Negate", cancellationToken);

    internal static async Task<Dictionary<string, int>> CountCallsAsync(
        string name, string source, Func<MethodBase, bool> matches, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Assembly program = context.LoadFromStream(stream);
            Type type = program.GetType(name) ?? throw new CheckFailedException("no program class");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                string function = method.Name.StartsWith("$body$", StringComparison.Ordinal) ? method.Name["$body$".Length..] : method.Name;
                counts[function] = counts.GetValueOrDefault(function) + CountCalls(method, matches);
            }

            return counts;
        }
        finally
        {
            context.Unload();
        }
    }

    internal static int CountCalls(MethodInfo method, Func<MethodBase, bool> matches)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        int count = 0;
        for (int i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x28)
            {
                continue;
            }

            int token = BitConverter.ToInt32(il, i + 1);
            try
            {
                MethodBase? called = method.Module.ResolveMethod(token);
                if (called is not null && matches(called))
                {
                    count++;
                    i += 4;
                }
            }
            catch (ArgumentException)
            {
                continue;
            }
        }

        return count;
    }
}
