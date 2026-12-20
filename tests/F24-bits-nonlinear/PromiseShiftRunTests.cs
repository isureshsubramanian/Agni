using System.Reflection;
using System.Runtime.Loader;
using Agni.Emit;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Examples.ExamplesKit;

namespace Agni.Tests.Bits;

internal static class PromiseShiftRunTests
{
    [Test]
    private static async Task A_left_shift_in_a_promise_that_loses_bits_stops_compiled_and_interpreted(CancellationToken cancellationToken)
    {
        foreach ((string name, string source, string output, string stop) in (ValueTuple<string, string, string, string>[])
        [
            (
                "f24ensuresbits",
                "fn f(x: Int) -> Int\n    ensures result << 62 != 7\n{\n    return x\n}\n\nfn main() {\n    print(\"{f(1)} {1 << 63} {3 << 63}\")\n    print(\"{f(2)}\")\n}\n",
                "1 -9223372036854775808 -9223372036854775808\n",
                "Agni stopped the program: a '<<' in the promise of f lost bits at f24ensuresbits.agni:2:20"
            ),
            (
                "f24requiresbits",
                "fn g(x: Int, n: Int) -> Int\n    requires (x << n) >= 0\n{\n    return x\n}\n\nfn main() {\n    print(\"{g(5, 0)}\")\n    print(\"{g(1, 63)}\")\n}\n",
                "5\n",
                "Agni stopped the program: a '<<' in the promise of g lost bits at f24requiresbits.agni:2:17"
            ),
            (
                "f24invariantbits",
                "fn main() {\n    var i = 0\n    while i < 3\n        invariant (i << 62) >= 0\n    {\n        print(\"{i}\")\n        i += 1\n    }\n}\n",
                "0\n1\n",
                "Agni stopped the program: a '<<' in a loop invariant in main lost bits at f24invariantbits.agni:4:22"
            ),
        ])
        {
            await BehaviourKit.SameAsInterpreterAsync(name, source, output, 70, stop, cancellationToken).ConfigureAwait(false);
        }

        await BehaviourKit.SameAsInterpreterAsync(
            "f24fixedshifts",
            "fn main() {\n    let x = [5, -7].length + 3\n    let y = 0 - x\n    print(\"{x << 3} {y << 3} {x >> 1} {y >> 1} {y >> 63} {1 << 63} {x << 0}\")\n}\n",
            "40 -40 2 -3 -1 -9223372036854775808 5\n",
            0,
            null,
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_proved_shift_count_drops_its_run_time_check_in_the_compiled_program(CancellationToken cancellationToken)
    {
        const string Spread = "fn spread(x: Int, n: Int) -> Int\n    requires n >= 0 and n <= 63\n{\n    return (x << n) | (x >> n)\n}\n\n";
        const string Guess = "fn guess(x: Int, n: Int) -> Int {\n    return x >> n\n}\n\n";
        const string Mask = "fn mask() -> Int {\n    var m = 0\n    for i in 0..64 {\n        m = m | (1 << i)\n    }\n    return m\n}\n\n";
        const string Half = "fn half(x: Int, n: Int) -> Int\n    requires n >= 0 and n <= 63\n{\n    return x >> n\n}\n\n";
        foreach ((string name, string source, string output, (string Function, int Checks)[] expected) in (ValueTuple<string, string, string, (string, int)[]>[])
        [
            (
                "f24shiftproved",
                Spread + Guess + Mask + "fn main() {\n    print(\"{spread(5, 1)} {spread(-8, 63)} {guess(-16, 2)} {mask()}\")\n}\n",
                "10 -1 -4 -1\n",
                [("spread", 0), ("guess", 1), ("mask", 0)]
            ),
            (
                "f24shiftpub",
                Spread + Half + Intent("Widens a number.") + "pub fn widen(x: Int, n: Int) -> Int\n    requires n >= 0 and n <= 63\n{\n    return (x << n) + half(x, n)\n}\n\n"
                + "fn main() {\n    print(\"{widen(3, 2)} {spread(1, 3)}\")\n}\n",
                "12 8\n",
                [("widen", 0), ("half", 0), ("spread", 0)]
            ),
        ])
        {
            Dictionary<string, int> counts = await ShiftChecksAsync(name, source, cancellationToken).ConfigureAwait(false);
            foreach ((string function, int checks) in expected)
            {
                Check.Equal(checks, counts[function], name + ": shift-count checks left in " + function);
            }

            await BehaviourKit.SameAsInterpreterAsync(name + "same", source, output, 0, null, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<Dictionary<string, int>> ShiftChecksAsync(string name, string source, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = CodeGenKit.Open(name);
        ProgramFiles files = await kit.CompileOrFailAsync(source, name + ".agni", cancellationToken).ConfigureAwait(false);
        byte[] image = await File.ReadAllBytesAsync(files.ProgramPath, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext(name, isCollectible: true);
        try
        {
            using var stream = new MemoryStream(image);
            Type type = context.LoadFromStream(stream).GetType(name) ?? throw new CheckFailedException("no program class");
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                counts[method.Name] = ShiftCalls(method);
            }

            return counts;
        }
        finally
        {
            context.Unload();
        }
    }

    private static int ShiftCalls(MethodInfo method)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        int count = 0;
        for (int i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x28)
            {
                continue;
            }

            try
            {
                MethodBase? called = method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1));
                if (called?.DeclaringType?.Name == "CheckedProgram" && called.Name is "ShiftLeft" or "ShiftRight")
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
