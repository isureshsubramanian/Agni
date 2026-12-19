using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CodeGenRunTests
{
    [Test(Smoke = true)]
    private static Task Hello_prints_one_line(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync("hello", "fn main() {\n    print(\"hello from Agni\")\n}\n", "hello from Agni\n", cancellationToken);

    [Test]
    private static Task Whole_number_arithmetic_follows_precedence_and_truncates(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "arith",
            "fn main() {\n    let a = 7\n    let b = 2\n    print(\"{a + b} {a - b * 3} {a / b} {-a / b} {a % 3} {-a % 3} {(a + 1) * b}\")\n}\n",
            "9 1 3 -3 1 -1 16\n",
            cancellationToken);

    [Test]
    private static Task Decimal_arithmetic_runs(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "floats",
            "fn main() {\n    let x = 1.5\n    print(\"{x + 2.25} {10.0 / 4.0} {x * -2.0} {7.5 % 2.0}\")\n}\n",
            "3.75 2.5 -3.0 1.5\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Factorial_recursion_runs(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "factorial",
            "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n\nfn main() {\n    print(\"{factorial(20)}\")\n}\n",
            "2432902008176640000\n",
            cancellationToken);

    [Test]
    private static Task Several_functions_call_each_other(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "fib",
            "fn fib(n: Int) -> Int {\n    if n < 2 {\n        return n\n    }\n    return fib(n - 1) + fib(n - 2)\n}\n\n"
            + "fn is_even(n: Int) -> Bool {\n    return n % 2 == 0\n}\n\n"
            + "fn main() {\n    let f = fib(20)\n    print(\"{f} {is_even(f)}\")\n}\n",
            "6765 false\n",
            cancellationToken);

    [Test]
    private static Task While_loop_with_break_and_continue(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "while",
            "fn main() {\n    var i = 0\n    var total = 0\n    while true {\n        i += 1\n        if i % 2 == 0 {\n            continue\n        }\n"
            + "        if i > 9 {\n            break\n        }\n        total += i\n    }\n    print(\"{i} {total}\")\n}\n",
            "11 25\n",
            cancellationToken);

    [Test]
    private static Task For_loop_over_a_range_with_break_and_continue(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "for",
            "fn main() {\n    var total = 0\n    for i in 0..10 {\n        if i == 3 {\n            continue\n        }\n        if i == 7 {\n            break\n        }\n"
            + "        total += i\n    }\n    print(\"{total}\")\n    for j in 5..5 {\n        print(\"never {j}\")\n    }\n}\n",
            "18\n",
            cancellationToken);

    [Test]
    private static Task For_loop_without_a_loop_value_repeats(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "forunderscore",
            "fn main() {\n    for _ in 0..3 {\n        print(\"hi\")\n    }\n}\n",
            "hi\nhi\nhi\n",
            cancellationToken);

    [Test]
    private static Task Nested_for_loops_break_only_the_inner_loop(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "nested",
            "fn main() {\n    var count = 0\n    for i in 0..4 {\n        for j in 0..4 {\n            if j > i {\n                break\n            }\n            count += 1\n        }\n    }\n    print(\"{count}\")\n}\n",
            "10\n",
            cancellationToken);

    [Test]
    private static Task If_gives_a_value(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "ifvalue",
            "fn sign(n: Int) -> Text {\n    let word = if n < 0 {\n        \"minus\"\n    } else if n == 0 {\n        \"zero\"\n    } else {\n        let big = n > 100\n        if big { \"big\" } else { \"plus\" }\n    }\n    return word\n}\n\n"
            + "fn main() {\n    print(\"{sign(-4)} {sign(0)} {sign(5)} {sign(500)}\")\n    let half = if true { 1.5 } else { 2.5 }\n    print(\"{half}\")\n}\n",
            "minus zero plus big\n1.5\n",
            cancellationToken);

    [Test]
    private static Task Interpolation_shows_each_type(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "interp",
            "fn main() {\n    let n = -5\n    let flag = n < 0\n    let name = \"Agni\"\n    print(\"n={n} flag={flag} name={name} not={not flag} braces=\\{x\\}\")\n}\n",
            "n=-5 flag=true name=Agni not=false braces={x}\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Decimals_print_by_D112(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "d112",
            "fn main() {\n    print(\"{3.0} {0.1} {1.5e20} {0.1 + 0.2} {1.0e-7} {100.0} {-0.5} {123456.789} {0.0001}\")\n}\n",
            "3.0 0.1 1.5e20 0.30000000000000004 1.0e-7 100.0 -0.5 123456.789 0.0001\n",
            cancellationToken);

    [Test]
    private static Task Round_takes_halves_away_from_zero(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "round",
            "fn main() {\n    let a = 2.5\n    let b = -2.5\n    let c = 0.5\n    let d = -0.5\n    let e = 2.4\n    let f = -2.6\n    let g = 1.5\n    let h = 7.0\n"
            + "    print(\"{a.round()} {b.round()} {c.round()} {d.round()} {e.round()} {f.round()} {g.round()} {h.round()}\")\n}\n",
            "3 -3 1 -1 2 -3 2 7\n",
            cancellationToken);

    [Test]
    private static Task To_float_converts_a_whole_number(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "tofloat",
            "fn main() {\n    let n = 7\n    print(\"{n.to_float() / 2.0} {n.to_float()}\")\n}\n",
            "3.5 7.0\n",
            cancellationToken);

    [Test]
    private static Task And_and_or_skip_the_right_side(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "shortcircuit",
            "fn loud(answer: Bool) -> Bool {\n    print(\"called\")\n    return answer\n}\n\n"
            + "fn main() {\n    let a = false and loud(true)\n    let b = true or loud(false)\n    let c = true and loud(false)\n    let d = false or loud(true)\n    print(\"{a} {b} {c} {d}\")\n}\n",
            "called\ncalled\nfalse true false true\n",
            cancellationToken);

    [Test]
    private static Task Comparisons_of_text_and_decimals(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "compare",
            "fn main() {\n    let t = \"tea\"\n    let u = \"tea\"\n    let nan = 0.0 / 0.0\n    print(\"{t == u} {t != u} {nan == nan} {nan != nan} {nan <= 1.0} {nan >= 1.0} {1.0 <= 1.0} {-3 <= -2} {-1 >= 0}\")\n}\n",
            "true false false true false false true true false\n",
            cancellationToken);

    [Test]
    private static Task Bit_operators_work_on_whole_numbers(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "bits",
            "fn main() {\n    print(\"{12 & 10} {12 | 10} {12 ^ 10} {1 << 4} {-16 >> 2} {~0}\")\n}\n",
            "8 14 6 16 -4 -1\n",
            cancellationToken);

    [Test]
    private static Task Compound_assignment_changes_a_var(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "compound",
            "fn main() {\n    var x = 10\n    x += 5\n    x -= 3\n    x *= 4\n    x /= 6\n    x %= 5\n    var y = 1.0\n    y /= 4.0\n    print(\"{x} {y}\")\n}\n",
            "3 0.25\n",
            cancellationToken);

    [Test]
    private static Task Ignoring_a_result_with_let_underscore_still_runs_the_call(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "letunderscore",
            "fn save(n: Int) -> Int {\n    print(\"saved {n}\")\n    return n\n}\n\nfn main() {\n    let _ = save(4)\n    print(\"done\")\n}\n",
            "saved 4\ndone\n",
            cancellationToken);

    [Test]
    private static Task Passing_assert_lets_the_program_continue(CancellationToken cancellationToken) =>
        CodeGenKit.PrintsAsync(
            "assertok",
            "fn main() {\n    let x = 3\n    assert x == 3\n    print(\"after\")\n}\n",
            "after\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static async Task Main_returning_Int_sets_the_exit_code(CancellationToken cancellationToken)
    {
        ProcessResult run = await CodeGenKit
            .RunSourceAsync("exitcode", "fn main() -> Int {\n    print(\"bye\")\n    return 3\n}\n", cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(3, run.ExitCode, "exit code. " + run.Error);
        Check.Equal("bye\n", run.Output, "what the program printed");
    }

    [Test]
    private static async Task Main_returning_zero_succeeds(CancellationToken cancellationToken)
    {
        ProcessResult run = await CodeGenKit
            .RunSourceAsync("exitzero", "fn main() -> Int {\n    if 1 > 2 {\n        return 9\n    }\n    return 0\n}\n", cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
    }

    [Test]
    private static async Task Sample_programs_print_what_their_expect_lines_say(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "fizz", "primes", "collatz" })
        {
            string source = await File.ReadAllTextAsync(CodeGenKit.SamplePath(name), cancellationToken).ConfigureAwait(false);
            string expected = string.Concat(source.Split('\n')
                .Where(static line => line.StartsWith("// expect: ", StringComparison.Ordinal))
                .Select(static line => line["// expect: ".Length..] + "\n"));
            using CodeGenKit kit = CodeGenKit.Open("sample-" + name);
            ProcessResult run = await kit.CompileAndRunAsync(source, "codegen-" + name + ".agni", cancellationToken).ConfigureAwait(false);
            Check.Equal(0, run.ExitCode, name + " exit code. " + run.Error);
            Check.Equal(expected, run.Output, "what " + name + " printed");
        }
    }
}
