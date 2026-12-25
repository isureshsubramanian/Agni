using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Web.Tests.Groundwork;

namespace Agni.Web.Tests.Failures;

internal static class FailureExpressionTests
{
    [Test]
    private static async Task Failure_helpers_preserve_values_and_evaluation_order(CancellationToken cancellationToken)
    {
        const string source = """
            choice Problem<T> {
                Missing
                Wrapped(problem: T) from T
            }

            fn find(mode: Int, mut order: List<Int>) -> Int? {
                mut order.push(1)
                if mode == 0 { return None }
                return Some(7)
            }

            fn reason(mut order: List<Int>) -> Text {
                mut order.push(2)
                return "absent"
            }

            fn convert(mode: Int, mut order: List<Int>) -> Result<Int, Problem<Text>> {
                let found = find(mode, mut order).or_err(reason(mut order))?
                return Ok(found)
            }

            fn lookup(mode: Int) -> Result<Int, Problem<Text>> {
                if mode == 1 { return None.or_err(problem: Missing) }
                let values: List<Int> = [7]
                return values.get(mode).or_err(Missing)
            }

            fn run(mode: Int) -> Text {
                var order: List<Int> = []
                let answer = convert(mode, mut order)
                let item = lookup(mode)
                return "{answer}|{item}|{order}"
            }
            """;

        using CompiledCode compiled = await CompiledCode.CompileHandlers("failure_helpers", source, [], cancellationToken).ConfigureAwait(false);
        (long Mode, string Answer, string Lookup)[] rows = [(0, "Err(Wrapped(problem: \"absent\"))", "Ok(7)"), (1, "Ok(7)", "Err(Missing)")];
        foreach (var row in rows)
        {
            string[] parts = ((string)compiled.Call("run", row.Mode)!).Split('|');
            Check.Equal(row.Answer, parts[0], "converted result");
            Check.Equal(row.Lookup, parts[1], "lookup result");
            Check.Equal("[1, 2]", parts[2], "receiver and argument evaluation");
        }
    }

    [Test]
    private static async Task Promises_see_success_and_failure_paths(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string source = """
            choice Problem { Wrapped(problem: Text) from Text }

            fn convert(found_option: Int?) -> Result<Int, Problem>
                ensures match result {
                    Ok(n) => n == n
                    Err(e) => match e { Wrapped(problem) => problem == "missing" }
                }
            {
                let found = found_option.or_err("missing")?
                return Ok(found)
            }
            """;

        foreach (bool valid in new[] { true, false })
        {
            string text = valid ? source : source.Replace("problem == \"missing\"", "problem == \"other\"", StringComparison.Ordinal);
            CheckedFile file = FailureChoiceTests.CheckSource(text, false, cancellationToken);
            Check.True(!file.HasErrors, Agni.Diagnostics.DiagnosticText.Format(file.AllDiagnostics));
            VerificationReport proof = await Counterexamples.VerifyAsync(CoreLowering.Lower(file), runMain: true, cancellationToken).ConfigureAwait(false);
            PromiseVerdict verdict = proof.Promises.Single();
            Check.Equal(valid, verdict.Proved, "promise proof");
            Check.Equal(!valid, verdict.IsBroken, "a false promise has a counterexample");
        }
    }

    [Test]
    private static async Task Early_ways_out_are_proved_with_the_state_they_leave(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Common = """
            choice Problem {
                Bad(why: Text) from Text
                Missing
            }

            record Box {
                v: Int
            }

            keeper Stock {
                var one: Int
                var two: Int

                invariant one == two
            }

            fn check_it(n: Int) -> Result<Nothing, Text>
                ensures match result {
                    Ok() => n > 0
                    Err(e) => n <= 0
                }
            {
                if n > 0 { return Ok() }
                return Err("low")
            }


            """;
        (string Function, bool Proved)[] rows =
        [
            ("fn f(b: Box, mut c: Box, a: Int?) -> Result<Int, Problem>\n    ensures c.v == b.v\n{\n    c.v = b.v\n    let x = a.or_err(\"none\")?\n    return Ok(x)\n}", true),
            ("fn f(b: Box, mut c: Box, a: Int?) -> Result<Int, Problem>\n    ensures c.v == b.v\n{\n    let x = a.or_err(\"none\")?\n    c.v = b.v\n    return Ok(x)\n}", false),
            ("fn f(a: Int?, mut n: Int) -> Result<Int, Problem>\n    requires n < 9\n    ensures n >= old(n) + 1\n{\n    n += 1\n    let x = a.or_err(Missing)?\n    n += 1\n    return Ok(x)\n}", true),
            ("fn f(a: Int?, mut n: Int) -> Result<Int, Problem>\n    requires n < 9\n    ensures n == old(n) + 2\n{\n    n += 1\n    let x = a.or_err(Missing)?\n    n += 1\n    return Ok(x)\n}", false),
            ("fn f(xs: List<Int>) -> Result<Int, Problem>\n    ensures match result {\n        Ok(y) => y == 1\n        Err(e) => e != Missing\n    }\n{\n    for x in xs {\n        check_it(x)?\n    }\n    return Ok(1)\n}", true),
            ("fn f(xs: List<Int>) -> Result<Int, Problem>\n    ensures match result {\n        Ok(y) => true\n        Err(e) => false\n    }\n{\n    for x in xs {\n        check_it(x)?\n    }\n    return Ok(1)\n}", false),
            ("fn f(s: Stock, a: Int?) -> Result<Int, Problem> {\n    with s {\n        let x = a.or_err(Missing)?\n        s.one = x\n        s.two = x\n        check_it(x)?\n    }\n    return Ok(1)\n}", true),
            ("fn f(s: Stock, n: Int) -> Result<Int, Problem> {\n    with s {\n        s.one = 7\n        check_it(n)?\n        s.two = 7\n    }\n    return Ok(1)\n}", false),
        ];

        foreach (var row in rows)
        {
            CheckedFile file = FailureChoiceTests.CheckSource(Common + row.Function + "\n", false, cancellationToken);
            Check.True(!file.HasErrors, row.Function + "\n" + Agni.Diagnostics.DiagnosticText.Format(file.AllDiagnostics));
            VerificationReport proof = await Counterexamples.VerifyAsync(CoreLowering.Lower(file), runMain: false, cancellationToken).ConfigureAwait(false);
            bool[] proved = [.. proof.Promises.Where(static p => p.Function == "f" && p.Promise.Kind == CorePromiseKind.Ensures).Select(static p => p.Proved),
                .. proof.Keepers.Select(static p => p.Proved)];
            Check.True(proved.Length > 0, row.Function);
            Check.Equal(row.Proved, proved.All(static p => p), row.Function);
        }
    }
}
