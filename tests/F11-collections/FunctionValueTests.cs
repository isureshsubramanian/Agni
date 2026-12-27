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
    private static Task Function_values_can_be_called_and_stored(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("inline",
                WithMain("    let double = fn(x: Int) -> Int { x * 2 }\n    print(\"{double(3)} {double(double(1))}\")\n    let both: fn(Int, Text) -> Text = fn(n: Int, t: Text) -> Text {\n        let pair = \"{t}{n}\"\n        return pair\n    }\n    print(both(1, \"x\"))\n    let say = fn(t: Text) { print(t) }\n    say(\"hi\")"),
                "6 4\nx1\nhi\n"),
            ("named",
                "fn double(x: Int) -> Int {\n    return x * 2\n}\n\nfn twice(f: fn(Int) -> Int, x: Int) -> Int {\n    return f(f(x))\n}\n\n" + WithMain("    print(\"{twice(double, 3)}\")\n    let g: fn(Int) -> Int = double\n    print(\"{g(5)}\")"),
                "12\n10\n"),
            (
                "stored",
                "record Rule {\n    name: Text\n    check: fn(Int) -> Bool\n}\n\nfn positive(n: Int) -> Bool {\n    return n > 0\n}\n\n"
                    + WithMain("    let rules = [Rule(name: \"pos\", check: positive), Rule(name: \"even\", check: fn(n: Int) -> Bool { n % 2 == 0 })]\n    for r in rules {\n        let rule = r.check\n        print(\"{r.name} {rule(4)} {rule(-3)}\")\n    }"),
                "pos true false\neven true false\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test(Smoke = true)]
    private static Task Generic_calls_infer_types_for_collections_and_function_values(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("generic",
                Apply + "fn shout(t: Text) -> Text {\n    return \"{t}!\"\n}\n\n" + WithMain("    print(\"{apply([1, 2, 3], fn(x: Int) -> Int { x * 10 })}\")\n    print(\"{apply([\"a\"], shout)}\")"),
                "[10, 20, 30]\n[\"a!\"]\n"),
            ("genericvalue",
                Apply + "fn same<T>(x: T) -> T {\n    return x\n}\n\n" + WithMain("    print(\"{apply([4, 5], same)}\")\n    let f: fn(Text) -> Text = same\n    print(f(\"ok\"))"),
                "[4, 5]\nok\n"),
            ("generic",
                "record Point {\n    x: Int\n}\n\nfn first<T>(xs: List<T>) -> T? {\n    if xs.length == 0 {\n        return None\n    }\n    return Some(xs[0])\n}\n\n"
                    + WithMain("    let none: List<Float> = []\n    print(\"{first([3, 4])} {first([\"a\"])} {first(none)}\")\n    let b: List<Byte> = [9]\n    print(\"{first(b)} {first([Point(x: 1)])}\")\n"
                    + "    match first([[5, 6]]) {\n        Some(row) => print(\"{row.length} {row[1]}\")\n        None => print(\"none\")\n    }"),
                "Some(3) Some(\"a\") None\nSome(9) Some(Point(x: 1))\n2 6\n"),
            ("genericmut",
                "fn append<T>(mut xs: List<T>, item: T) {\n    mut xs.push(item)\n}\n\nfn twice<T>(item: T) -> List<T> {\n    var xs: List<T> = []\n    append(mut xs, item)\n    append(mut xs, item)\n    return xs\n}\n\n"
                    + "fn count<A, B>(xs: List<A>, ys: List<B>) -> Int {\n    return xs.length + ys.length\n}\n\n"
                    + WithMain("    let words = twice(\"hi\")\n    var rows = twice([1])\n    var row = rows[0]\n    mut row.push(2)\n    print(\"{words.length} {words[1]} {rows[0].length} {row.length} {count([1.5], words)}\")"),
                "2 hi 1 2 3\n"),
            ("genericplaces",
                "fn one<T>(x: T) -> T? {\n    return Some(x)\n}\n\nfn two<A, T>(a: A, x: T) -> T? {\n    return Some(x)\n}\n\nfn fits<T>(x: T) -> Result<T, Text> {\n    return Ok(x)\n}\n\nfn wrong<A, T>(a: A, x: T) -> Result<A, T> {\n    return Err(x)\n}\n\nfn good<A, T>(a: A, x: T) -> Result<T, Text> {\n    return Ok(x)\n}\n\n"
                    + WithMain("    print(\"{one(1)} {two(1, \"hi\")} {fits(2)} {wrong(1, 2.5)} {good(1, true)}\")"),
                "Some(1) Some(\"hi\") Ok(2) Err(2.5) Ok(true)\n"),
            ("genericresult",
                "fn at<T>(xs: List<T>, i: Int) -> Result<T, Text> {\n    if i < 0 or i >= xs.length {\n        return Err(\"no item {i}\")\n    }\n    return Ok(xs[i])\n}\n\n"
                    + WithMain("    let words = [\"a\"]\n    print(\"{at([1, 2], 1)} {at(words, 3)}\")"),
                "Ok(2) Err(\"no item 3\")\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task Closures_keep_the_values_they_capture(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("captures",
                Apply + "fn add_all(xs: List<Int>, step: Int) -> List<Int> {\n    let extra = 1\n    return apply(xs, fn(x: Int) -> Int { x + step + extra })\n}\n\n"
                    + WithMain("    let names = [\"a\", \"b\"]\n    let has = fn(n: Text) -> Bool { names.contains(n) }\n    print(\"{add_all([1, 2], 10)} {has(\"b\")} {has(\"c\")}\")"),
                "[12, 13] true false\n"),
            ("capturecopy",
                WithMain("    var xs = [1, 2]\n    let kept = xs\n    let count = fn() -> Int { kept.length }\n    mut xs.push(3)\n    print(\"{count()} {xs.length}\")"),
                "2 3\n"),
            ("returned",
                "fn adder(n: Int) -> fn(Int) -> Int {\n    return fn(x: Int) -> Int { x + n }\n}\n\n" + WithMain("    let add5 = adder(5)\n    let make = fn(a: Int) -> fn(Int) -> Int { fn(b: Int) -> Int { a * b } }\n    let triple = make(3)\n    print(\"{add5(1)} {triple(4)}\")"),
                "6 12\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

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
    private static async Task Function_values_require_supported_types_and_arguments(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("call arguments",
                "    let f = fn(x: Int) -> Int { x }\n    print(\"{f(\"a\")}\")",
                static source =>
                {
                    BodyRejectedWith(source, DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f(1, 2)}\")", DiagnosticCodes.WrongArgumentCount);
                    Diagnostic label = BodyRejectedWith("    let f = fn(x: Int) -> Int { x }\n    print(\"{f(x: 1)}\")", DiagnosticCodes.ArgumentNameMismatch);
                    Check.Contains("without labels", label.Message);
                    BodyRejectedWith("    let f: fn(Int) -> Int = fn(x: Text) -> Int { 1 }", DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("    let f = fn(x: Int) -> Int { \"a\" }", DiagnosticCodes.TypeMismatch);
                    BodyRejectedWith("    let n = 3\n    print(\"{n(1)}\")", DiagnosticCodes.NotAFunction);
                }),
            ("unsupported function values",
                "    let f = fn(mut x: Int) { print(\"{x}\") }",
                static source =>
                {
                    Diagnostic mutParameter = BodyRejectedWith(source, DiagnosticCodes.NotYetSupported);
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
                }),
            ("generic function value type",
                "fn same<T>(x: T) -> T {\n    return x\n}\n\nfn main() {\n    let f = same\n}\n",
                static source =>
                {
                    Diagnostic unknown = RejectedWith(source, DiagnosticCodes.FunctionValueTypeNotKnown);
                    Check.Equal("same", Underlined(unknown), "the name");
                    Accepted(CheckText("fn same<T>(x: T) -> T {\n    return x\n}\n\nfn main() {\n    let f: fn(Int) -> Int = same\n    print(\"{f(1)}\")\n}\n"));
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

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
