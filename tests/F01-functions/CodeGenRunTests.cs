using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenRunTests
{
    [Test]
    private static Task Compiled_program_output_and_line_endings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("compiled program output and exit codes", Compiled_program_output_and_exit_codes),
                ("print uses line feeds in both execution modes", Owner202PrintTests.Print_uses_line_feeds_in_both_execution_modes),
            ],
            cancellationToken);

    private static async Task Compiled_program_output_and_exit_codes(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] programs =
        [
            (
                "Whole number arithmetic follows precedence and truncates",
                "arith",
                "fn main() {\n    let a = 7\n    let b = 2\n    print(\"{a + b} {a - b * 3} {a / b} {-a / b} {a % 3} {-a % 3} {(a + 1) * b}\")\n}\n",
                "9 1 3 -3 1 -1 16\n"),
            (
                "Decimal arithmetic runs",
                "floats",
                "fn main() {\n    let x = 1.5\n    print(\"{x + 2.25} {10.0 / 4.0} {x * -2.0} {7.5 % 2.0}\")\n}\n",
                "3.75 2.5 -3.0 1.5\n"),
            (
                "Several functions call each other",
                "fib",
                "fn fib(n: Int) -> Int {\n    if n < 2 {\n        return n\n    }\n    return fib(n - 1) + fib(n - 2)\n}\n\n"
                    + "fn is_even(n: Int) -> Bool {\n    return n % 2 == 0\n}\n\n"
                    + "fn main() {\n    let f = fib(20)\n    print(\"{f} {is_even(f)}\")\n}\n",
                "6765 false\n"),
            (
                "While loop with break and continue",
                "while",
                "fn main() {\n    var i = 0\n    var total = 0\n    while true {\n        i += 1\n        if i % 2 == 0 {\n            continue\n        }\n"
                    + "        if i > 9 {\n            break\n        }\n        total += i\n    }\n    print(\"{i} {total}\")\n}\n",
                "11 25\n"),
            (
                "For loop over a range with break and continue",
                "for",
                "fn main() {\n    var total = 0\n    for i in 0..10 {\n        if i == 3 {\n            continue\n        }\n        if i == 7 {\n            break\n        }\n"
                    + "        total += i\n    }\n    print(\"{total}\")\n    for j in 5..5 {\n        print(\"never {j}\")\n    }\n}\n",
                "18\n"),
            (
                "For loop without a loop value repeats",
                "forunderscore",
                "fn main() {\n    for _ in 0..3 {\n        print(\"hi\")\n    }\n}\n",
                "hi\nhi\nhi\n"),
            (
                "Nested for loops break only the inner loop",
                "nested",
                "fn main() {\n    var count = 0\n    for i in 0..4 {\n        for j in 0..4 {\n            if j > i {\n                break\n            }\n            count += 1\n        }\n    }\n    print(\"{count}\")\n}\n",
                "10\n"),
            (
                "If gives a value",
                "ifvalue",
                "fn sign(n: Int) -> Text {\n    let word = if n < 0 {\n        \"minus\"\n    } else if n == 0 {\n        \"zero\"\n    } else {\n        let big = n > 100\n        if big { \"big\" } else { \"plus\" }\n    }\n    return word\n}\n\n"
                    + "fn main() {\n    print(\"{sign(-4)} {sign(0)} {sign(5)} {sign(500)}\")\n    let half = if true { 1.5 } else { 2.5 }\n    print(\"{half}\")\n}\n",
                "minus zero plus big\n1.5\n"),
            (
                "Interpolation shows each type",
                "interp",
                "fn main() {\n    let n = -5\n    let flag = n < 0\n    let name = \"Agni\"\n    print(\"n={n} flag={flag} name={name} not={not flag} braces=\\{x\\}\")\n}\n",
                "n=-5 flag=true name=Agni not=false braces={x}\n"),
            (
                "Round takes halves away from zero",
                "round",
                "fn main() {\n    let a = 2.5\n    let b = -2.5\n    let c = 0.5\n    let d = -0.5\n    let e = 2.4\n    let f = -2.6\n    let g = 1.5\n    let h = 7.0\n"
                    + "    print(\"{a.round()} {b.round()} {c.round()} {d.round()} {e.round()} {f.round()} {g.round()} {h.round()}\")\n}\n",
                "3 -3 1 -1 2 -3 2 7\n"),
            (
                "To float converts a whole number",
                "tofloat",
                "fn main() {\n    let n = 7\n    print(\"{n.to_float() / 2.0} {n.to_float()}\")\n}\n",
                "3.5 7.0\n"),
            (
                "And and or skip the right side",
                "shortcircuit",
                "fn loud(answer: Bool) -> Bool {\n    print(\"called\")\n    return answer\n}\n\n"
                    + "fn main() {\n    let a = false and loud(true)\n    let b = true or loud(false)\n    let c = true and loud(false)\n    let d = false or loud(true)\n    print(\"{a} {b} {c} {d}\")\n}\n",
                "called\ncalled\nfalse true false true\n"),
            (
                "Comparisons of text and decimals",
                "compare",
                "fn main() {\n    let t = \"tea\"\n    let u = \"tea\"\n    let nan = 0.0 / 0.0\n    print(\"{t == u} {t != u} {nan == nan} {nan != nan} {nan <= 1.0} {nan >= 1.0} {1.0 <= 1.0} {-3 <= -2} {-1 >= 0}\")\n}\n",
                "true false false true false false true true false\n"),
            (
                "Bit operators work on whole numbers",
                "bits",
                "fn main() {\n    print(\"{12 & 10} {12 | 10} {12 ^ 10} {1 << 4} {-16 >> 2} {~0}\")\n}\n",
                "8 14 6 16 -4 -1\n"),
            (
                "Compound assignment changes a var",
                "compound",
                "fn main() {\n    var x = 10\n    x += 5\n    x -= 3\n    x *= 4\n    x /= 6\n    x %= 5\n    var y = 1.0\n    y /= 4.0\n    print(\"{x} {y}\")\n}\n",
                "3 0.25\n"),
            (
                "Ignoring a result with let underscore still runs the call",
                "letunderscore",
                "fn save(n: Int) -> Int {\n    print(\"saved {n}\")\n    return n\n}\n\nfn main() {\n    let _ = save(4)\n    print(\"done\")\n}\n",
                "saved 4\ndone\n"),
            (
                "Passing assert lets the program continue",
                "assertok",
                "fn main() {\n    let x = 3\n    assert x == 3\n    print(\"after\")\n}\n",
                "after\n"),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => CodeGenKit.PrintsAsync(row.Name, row.Source, row.Output, token),
            cancellationToken).ConfigureAwait(false);

        await VerifyExitAsync(
            "exitzero",
            "fn main() -> Int {\n    if 1 > 2 {\n        return 9\n    }\n    return 0\n}\n",
            0, output: null, cancellationToken).ConfigureAwait(false);

        string[] samples = ["fizz", "primes", "collatz"];
        await FunctionRows.RunAsync(
            samples,
            static name => name,
            static async (name, token) =>
            {
                string source = await File.ReadAllTextAsync(CodeGenKit.SamplePath(name), token).ConfigureAwait(false);
                string expectPrefix = new string('/', 2) + " expect: ";
                string expected = string.Concat(source.Split('\n')
                    .Where(line => line.StartsWith(expectPrefix, StringComparison.Ordinal))
                    .Select(line => line[expectPrefix.Length..] + "\n"));
                using CodeGenKit kit = CodeGenKit.Open("sample-" + name);
                ProcessResult run = await kit.CompileAndRunAsync(source, "codegen-" + name + ".agni", token).ConfigureAwait(false);
                Check.Equal(0, run.ExitCode, name + " exit code. " + run.Error);
                Check.Equal(expected, run.Output, "what " + name + " printed");
            },
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] programs =
        [
            ("Hello prints one line", "hello", "fn main() {\n    print(\"hello from Agni\")\n}\n", "hello from Agni\n"),
            (
                "Factorial recursion runs",
                "factorial",
                "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(20)}\")\n}\n",
                "2432902008176640000\n"),
            (
                "Decimals print by D112",
                "d112",
                "fn main() {\n    print(\"{3.0} {0.1} {1.5e20} {0.1 + 0.2} {1.0e-7} {100.0} {-0.5} {123456.789} {0.0001}\")\n}\n",
                "3.0 0.1 1.5e20 0.30000000000000004 1.0e-7 100.0 -0.5 123456.789 0.0001\n"),
        ];
        await FunctionRows.RunAsync(
            programs,
            static row => row.Label,
            static (row, token) => CodeGenKit.PrintsAsync(row.Name, row.Source, row.Output, token),
            cancellationToken).ConfigureAwait(false);

        await VerifyExitAsync(
            "exitcode", "fn main() -> Int {\n    print(\"bye\")\n    return 3\n}\n",
            3, "bye\n", cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyExitAsync(
        string name, string source, int exitCode, string? output, CancellationToken cancellationToken)
    {
        ProcessResult run = await CodeGenKit.RunSourceAsync(name, source, cancellationToken).ConfigureAwait(false);
        Check.Equal(exitCode, run.ExitCode, $"{name} exit code. {run.Error}");
        if (output is not null)
        {
            Check.Equal(output, run.Output, $"{name}: what the program printed");
        }
    }
}
