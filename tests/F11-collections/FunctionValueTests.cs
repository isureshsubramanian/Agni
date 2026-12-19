using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Collections.CollectionsKit;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Collections;

internal static class FunctionValueTests
{
    private const string Apply = "fn apply<T>(xs: List<T>, f: fn(T) -> T) -> List<T> {\n    var made: List<T> = []\n    for x in xs {\n        mut made.push(f(x))\n    }\n    return made\n}\n\n";

    [Test(Smoke = true)]
    private static Task An_inline_function_is_a_value_that_can_be_called(CancellationToken cancellationToken) =>
        RunsAsync(
            "inline",
            WithMain("    let double = fn(x: Int) -> Int { x * 2 }\n    print(\"{double(3)} {double(double(1))}\")\n    let both: fn(Int, Text) -> Text = fn(n: Int, t: Text) -> Text {\n        let pair = \"{t}{n}\"\n        return pair\n    }\n    print(both(1, \"x\"))\n    let say = fn(t: Text) { print(t) }\n    say(\"hi\")"),
            "6 4\nx1\nhi\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_named_function_is_passed_by_its_name(CancellationToken cancellationToken) =>
        RunsAsync(
            "named",
            "fn double(x: Int) -> Int {\n    return x * 2\n}\n\nfn twice(f: fn(Int) -> Int, x: Int) -> Int {\n    return f(f(x))\n}\n\n" + WithMain("    print(\"{twice(double, 3)}\")\n    let g: fn(Int) -> Int = double\n    print(\"{g(5)}\")"),
            "12\n10\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_generic_function_takes_a_function_value(CancellationToken cancellationToken) =>
        RunsAsync(
            "generic",
            Apply + "fn shout(t: Text) -> Text {\n    return \"{t}!\"\n}\n\n" + WithMain("    print(\"{apply([1, 2, 3], fn(x: Int) -> Int { x * 10 })}\")\n    print(\"{apply([\"a\"], shout)}\")"),
            "[10, 20, 30]\n[\"a!\"]\n",
            cancellationToken);

    [Test]
    private static Task An_inline_function_reads_frozen_values_around_it(CancellationToken cancellationToken) =>
        RunsAsync(
            "captures",
            Apply + "fn add_all(xs: List<Int>, step: Int) -> List<Int> {\n    let extra = 1\n    return apply(xs, fn(x: Int) -> Int { x + step + extra })\n}\n\n"
                + WithMain("    let names = [\"a\", \"b\"]\n    let has = fn(n: Text) -> Bool { names.contains(n) }\n    print(\"{add_all([1, 2], 10)} {has(\"b\")} {has(\"c\")}\")"),
            "[12, 13] true false\n",
            cancellationToken);

    [Test]
    private static Task A_captured_list_keeps_its_value_when_the_original_name_is_reused(CancellationToken cancellationToken) =>
        RunsAsync(
            "capturecopy",
            WithMain("    var xs = [1, 2]\n    let kept = xs\n    let count = fn() -> Int { kept.length }\n    mut xs.push(3)\n    print(\"{count()} {xs.length}\")"),
            "2 3\n",
            cancellationToken);

    [Test]
    private static Task Function_values_can_be_kept_in_lists_and_records(CancellationToken cancellationToken) =>
        RunsAsync(
            "stored",
            "record Rule {\n    name: Text\n    check: fn(Int) -> Bool\n}\n\nfn positive(n: Int) -> Bool {\n    return n > 0\n}\n\n"
                + WithMain("    let rules = [Rule(name: \"pos\", check: positive), Rule(name: \"even\", check: fn(n: Int) -> Bool { n % 2 == 0 })]\n    for r in rules {\n        let rule = r.check\n        print(\"{r.name} {rule(4)} {rule(-3)}\")\n    }"),
            "pos true false\neven true false\n",
            cancellationToken);

    [Test]
    private static Task A_function_value_can_give_back_a_function_value(CancellationToken cancellationToken) =>
        RunsAsync(
            "returned",
            "fn adder(n: Int) -> fn(Int) -> Int {\n    return fn(x: Int) -> Int { x + n }\n}\n\n" + WithMain("    let add5 = adder(5)\n    let make = fn(a: Int) -> fn(Int) -> Int { fn(b: Int) -> Int { a * b } }\n    let triple = make(3)\n    print(\"{add5(1)} {triple(4)}\")"),
            "6 12\n",
            cancellationToken);

    [Test]
    private static Task A_stop_inside_a_function_value_names_the_line_inside_it(CancellationToken cancellationToken) =>
        StopsAsync(
            "fnstop",
            WithMain("    let xs = [1]\n    let at = fn(i: Int) -> Int { xs[i] }\n    print(\"{at(0)}\")\n    print(\"{at(4)}\")"),
            "1\n",
            "Agni stopped the program: list index out of range in a list of 1 item with index 4 at f11fnstop.agni:3:36",
            cancellationToken);

    [Test(Smoke = true)]
    private static async Task An_inline_function_cannot_reach_a_changeable_value_outside_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic read = BodyRejectedWith("    var total = 0\n    let add = fn(x: Int) -> Int { x + total }", DiagnosticCodes.FunctionValueReachesOut);
        Check.Contains("'total' is a 'var'", read.Message);
        Check.Equal("total", Underlined(read), "the var");
        BodyRejectedWith("    var n = 0\n    let bump = fn() { n = n + 1 }", DiagnosticCodes.FunctionValueReachesOut);
        BodyRejectedWith("    var xs = [1]\n    let grow = fn() { mut xs.push(2) }", DiagnosticCodes.FunctionValueReachesOut);
        RejectedWith("fn f(mut xs: List<Int>) {\n    let n = fn() -> Int { xs.length }\n}\n\nfn main() {\n}\n", DiagnosticCodes.FunctionValueReachesOut);
        Accepted(CheckBody("    let total = 3\n    let add = fn(x: Int) -> Int { x + total }\n    print(\"{add(1)}\")"));
        Accepted(CheckBody("    let add = fn(x: Int) -> Int {\n        var sum = x\n        sum = sum + 1\n        sum\n    }\n    print(\"{add(1)}\")"));
    }

    [Test]
    private static async Task A_function_value_is_called_with_the_right_arguments(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f(\"a\")}\")", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f(1, 2)}\")", DiagnosticCodes.WrongArgumentCount);
        Diagnostic label = BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f(x: 1)}\")", DiagnosticCodes.ArgumentNameMismatch);
        Check.Contains("without labels", label.Message);
        BodyRejectedWith("    let f: fn(Int) -> Int = fn(x: Text) -> Int { 1 }", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let f = fn(x: Int) -> Int { \"a\" }", DiagnosticCodes.TypeMismatch);
        BodyRejectedWith("    let n = 3\n    print(\"{n(1)}\")", DiagnosticCodes.NotAFunction);
    }

    [Test]
    private static async Task Undecided_kinds_of_function_value_are_refused_clearly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic mutParameter = BodyRejectedWith("    let f = fn(mut x: Int) { print(\"{x}\") }", DiagnosticCodes.NotYetSupported);
        Check.Contains("'mut' parameter", mutParameter.Message);
        BodyRejectedWith("    let f: fn(owned List<Int>) = fn(xs: List<Int>) { print(\"{xs}\") }", DiagnosticCodes.NotYetSupported);
        RejectedWith("fn grow(mut xs: List<Int>) {\n    mut xs.push(1)\n}\n\nfn main() {\n    let g = grow\n}\n", DiagnosticCodes.NotYetSupported);
        Diagnostic promised = RejectedWith("fn half(x: Int) -> Int\n    requires x > 0\n{\n    return x / 2\n}\n\nfn main() {\n    let g = half\n}\n", DiagnosticCodes.NotYetSupported);
        Check.Contains("'requires' promise", promised.Message);
        Diagnostic asyncValue = RejectedWith("""
            async fn work() {}

            fn replace(mut callback: fn()) {
                callback = work
            }

            fn main() {}
            """, DiagnosticCodes.NotYetSupported);
        Check.Contains("async function", asyncValue.Message);
        BodyRejectedWith("    let f = print", DiagnosticCodes.NotYetSupported);
        RejectedWith("fn adder(n: Int) -> fn(Int) -> Int {\n    return fn(x: Int) -> Int { x + n }\n}\n\nfn main() {\n    print(\"{adder(1)(2)}\")\n}\n", DiagnosticCodes.NotYetSupported);
    }

    [Test]
    private static async Task A_generic_function_used_as_a_value_needs_a_written_function_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic unknown = RejectedWith("fn same<T>(x: T) -> T {\n    return x\n}\n\nfn main() {\n    let f = same\n}\n", DiagnosticCodes.FunctionValueTypeNotKnown);
        Check.Equal("same", Underlined(unknown), "the name");
        Accepted(CheckText("fn same<T>(x: T) -> T {\n    return x\n}\n\nfn main() {\n    let f: fn(Int) -> Int = same\n    print(\"{f(1)}\")\n}\n"));
    }

    [Test]
    private static Task A_generic_function_passed_by_name_gets_its_types_from_the_parameter(CancellationToken cancellationToken) =>
        RunsAsync(
            "genericvalue",
            Apply + "fn same<T>(x: T) -> T {\n    return x\n}\n\n" + WithMain("    print(\"{apply([4, 5], same)}\")\n    let f: fn(Text) -> Text = same\n    print(f(\"ok\"))"),
            "[4, 5]\nok\n",
            cancellationToken);

    [Test]
    private static async Task A_promise_cannot_call_a_function_value(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic direct = RejectedWith("fn f(g: fn(Int) -> Int) -> Int\n    ensures g(1) > 0\n{\n    return 1\n}\n\nfn main() {\n}\n", DiagnosticCodes.PromiseHasSideEffect);
        Check.Contains("function value 'g'", direct.Message);
        Diagnostic through = RejectedWith("fn call(g: fn(Int) -> Int) -> Int {\n    return g(1)\n}\n\nfn f(g: fn(Int) -> Int) -> Int\n    ensures call(g) > 0\n{\n    return 1\n}\n\nfn main() {\n}\n", DiagnosticCodes.PromiseHasSideEffect);
        Check.Contains("calls the function value 'g'", through.Message);
    }

    [Test]
    private static async Task Inline_functions_are_lifted_into_their_own_core_functions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn main() {\n    let n = 2\n    let f = fn(x: Int) -> Int { x * n }\n    print(\"{f(3)}\")\n}\n");
        string core = CorePrinter.Print(CoreLowering.Lower(file));
        Check.Contains("fn $fn$main$1(", core);
        Check.Contains("(fn $fn$main$1 (CaptureMake n))", core);
        Check.Contains("(CallValue f 3)", core);
    }

    [Test]
    private static Task Function_values_with_more_than_16_inputs_are_built_passed_and_called(CancellationToken cancellationToken)
    {
        static string Names(int count, string type) => string.Join(", ", Enumerable.Range(1, count).Select(i => $"a{i}: {type}"));
        static string Types(int count, string type) => string.Join(", ", Enumerable.Repeat(type, count));
        static string Numbers(int count) => string.Join(", ", Enumerable.Range(1, count));
        string source = $"fn sum17({Names(17, "Int")}) -> Int {{\n    return {string.Join(" + ", Enumerable.Range(1, 17).Select(i => $"a{i}"))}\n}}\n\n"
            + $"fn run17(f: fn({Types(17, "Int")}) -> Int) -> Int {{\n    return f({Numbers(17)})\n}}\n\n"
            + $"fn pick<T>(f: fn({Types(17, "T")}) -> T, x: T, y: T) -> T {{\n    return f(x, {Types(15, "y")}, x)\n}}\n\n"
            + $"fn last17<T>({Names(17, "T")}) -> T {{\n    return a17\n}}\n\n"
            + $"record Holder {{\n    name: Text\n    act: fn({Types(20, "Int")})\n}}\n\n"
            + $"fn make20(base: Int) -> fn({Types(20, "Int")}) {{\n    return fn({Names(20, "Int")}) {{ print(\"{{base + a1 + a20}}\") }}\n}}\n\n"
            + WithMain(
                $"    let scale = 2\n    let scaled = fn({Names(17, "Int")}) -> Int {{ (a1 + a17) * scale }}\n"
                + $"    let fs: List<fn({Types(17, "Int")}) -> Int> = [sum17, scaled]\n    for f in fs {{\n        print(\"{{run17(f)}}\")\n    }}\n"
                + $"    let p: fn({Types(17, "Text")}) -> Text = last17\n    print(pick(p, \"x\", \"y\"))\n"
                + $"    let h = Holder(name: \"h\", act: make20(100))\n    let act = h.act\n    act({Numbers(20)})");
        return RunsAsync("wide", source, "153\n36\nx\n121\n", cancellationToken);
    }

    [Test]
    private static async Task Inline_functions_format_on_one_line_when_short(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = "fn apply(f: fn(Int) -> Int) -> Int {\n    return f(1)\n}\n\nfn main() {\n    print(\"{apply(fn(x: Int) -> Int { x * 2 })}\")\n}\n";
        Agni.Tests.Tooling.FormatterKit.Same(text, text);
    }
}
