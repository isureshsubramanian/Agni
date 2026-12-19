using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreLoweringTests
{
    [Test]
    private static Task Core_lowering_and_interpreted_execution(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("lowering programs to core", Lowering_programs_to_core),
                ("interpreted program results and stops", CoreInterpreterTests.Interpreted_program_results_and_stops),
            ],
            cancellationToken);

    private static async Task Lowering_programs_to_core(CancellationToken cancellationToken)
    {
        (string Label, string Source, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "For with underscore counts with a hidden counter only",
                "fn main() {\n    for _ in 0..3 {\n        print(\"hi\")\n    }\n}\n",
                static file =>
                {
                    if (file.HasErrors)
                    {
                        Check.SameItems(
                            [DiagnosticCodes.UnderscoreNotAName.Code],
                            file.AllDiagnostics.Select(d => d.Code),
                            "this copy of the checker predates D-137 and refuses only the underscore");
                        return;
                    }

                    CoreFunction main = CoreLowering.Lower(file).Main!;
                    Check.SameItems(["$t1", "$t2"], main.Locals.Select(l => l.Name), "only the hidden counter and end");
                    var loop = (CoreLoop)main.Body[2];
                    Check.True(loop.Body[0] is CoreDo, "the body starts with the print, no loop value is set");
                }),
            (
                "A file with errors is refused",
                "fn main() {\n    let x: Int = true\n}\n",
                static file =>
                {
                    Check.True(file.HasErrors, "the file has an error");
                    try
                    {
                        CoreLowering.Lower(file);
                    }
                    catch (ArgumentException refused)
                    {
                        Check.Contains("has errors", refused.Message);
                        return;
                    }

                    Check.Fail("lowering a file with errors must be refused");
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(CoreKit.Checked(row.Source)),
            cancellationToken);

        (string Label, string Source, Func<string, CoreProgram> Read, Action<CoreProgram> Verify)[] loweredSources =
        [
            (
                "Var and compound assignment become set with checked operation",
                "    var x = 1\n    x += 2\n    x = x * 3",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    Check.Equal(CoreLocalKind.Var, main.Locals[0].Kind, "x is a var");
                    Check.True(main.Locals[0].IsChangeable, "a var can change");
                    Check.Contains("set x = (AddInt x 2)", CorePrinter.Print(main));
                    Check.Contains("set x = (MultiplyInt x 3)", CorePrinter.Print(main));
                    var add = (CorePrimitive)((CoreSet)main.Body[1]).Value;
                    Check.Equal("+=", program.Source.Text.Substring(add.Span.Start, add.Span.Length), "the operation's span is the operator");
                }),
            (
                "A function that gives nothing ends with an explicit return",
                "    print(\"hi\")",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    Check.Equal(CoreType.Nothing, main.ReturnType, "return type");
                    Check.True(main.Body[^1] is CoreJump { Kind: CoreJumpKind.Return, Value: null }, "last statement is return");
                    Check.True(main.Body[0] is CoreDo { Value: CorePrimitive { Operation: CoreOperation.Print } }, "print is a Do of Print");
                }),
            (
                "If else if chain becomes nested if statements",
                "fn f(n: Int) {\n    if n < 0 {\n        print(\"a\")\n    } else if n == 0 {\n        print(\"b\")\n    } else {\n        print(\"c\")\n    }\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Equal(
                        "fn f(n: Int) -> Nothing\n  if (Less n 0)\n    do (Print \"a\")\n  else\n    if (Equal n 0)\n      do (Print \"b\")\n    else\n      do (Print \"c\")\n  return\n",
                        CoreKit.Printed(program, "f"),
                        "core form");
                }),
            (
                "If value with plain branches becomes choose",
                "fn f(n: Int) -> Int {\n    return if n < 0 { 0 - n } else if n == 0 { 1 } else { n }\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Equal(
                        "fn f(n: Int) -> Int\n  return (choose (Less n 0) (SubtractInt 0 n) (choose (Equal n 0) 1 n))\n",
                        CoreKit.Printed(program, "f"),
                        "core form");
                }),
            (
                "If value with statements uses a temporary",
                "fn f(n: Int) -> Int {\n    let x = if n > 0 {\n        let d = n * 2\n        d + 1\n    } else {\n        0\n    }\n    return x\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Equal(
                        "fn f(n: Int) -> Int\n  local let d: Int\n  local temporary $t1: Int\n  local let x: Int\n  if (Greater n 0)\n    set d = (MultiplyInt n 2)\n    set $t1 = (AddInt d 1)\n  else\n    set $t1 = 0\n  set x = $t1\n  return x\n",
                        CoreKit.Printed(program, "f"),
                        "core form");
                }),
            (
                "If value with a returning branch jumps out",
                "fn f(n: Int) -> Int {\n    let x = if n < 0 {\n        return 0\n    } else {\n        n\n    }\n    return x\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains("  if (Less n 0)\n    return 0\n  else\n    set $t1 = n\n  set x = $t1\n", CoreKit.Printed(program, "f"));
                }),
            (
                "While becomes a loop with its condition",
                "    var i = 0\n    while i < 3 {\n        i += 1\n    }",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    var loop = (CoreLoop)main.Body[1];
                    Check.Equal(0, loop.Before.Count, "nothing before the test");
                    Check.Equal(0, loop.Next.Count, "no next part");
                    Check.Equal("(Less i 3)", CorePrinter.Print(loop.Condition), "condition");
                }),
            (
                "For over a range uses a counter and an end",
                "    for i in 1..4 {\n        print(\"{i}\")\n    }",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    Check.Equal(
                        "fn main() -> Nothing\n  local temporary $t1: Int\n  local temporary $t2: Int\n  local loopvalue i: Int\n  set $t1 = 1\n  set $t2 = 4\n  loop #0\n    while (Less $t1 $t2)\n    set i = $t1\n    do (Print (TextOf i))\n    next\n      set $t1 = (AddInt $t1 1)\n  return\n",
                        CorePrinter.Print(main),
                        "core form");
                }),
            (
                "Break and continue name the innermost loop",
                "    while true {\n        for i in 0..3 {\n            if i == 1 {\n                continue\n            }\n            break\n        }\n        break\n    }",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    string printed = CorePrinter.Print(main);
                    Check.Contains("continue #1", printed);
                    Check.Contains("break #1", printed);
                    Check.Contains("break #0", printed);
                }),
            (
                "And or not become choose and not",
                "fn f(a: Bool, b: Bool) -> Bool {\n    return a and not b or b\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains("return (choose (choose a (Not b) false) true b)", CoreKit.Printed(program, "f"));
                }),
            (
                "And whose right side needs statements keeps short circuit",
                "fn f(a: Bool, n: Int) -> Bool {\n    return a and if n > 0 {\n        let m = n - 1\n        m == 0\n    } else {\n        false\n    }\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    string printed = CoreKit.Printed(program, "f");
                    Check.Contains("  set $t2 = a\n  if $t2\n    if (Greater n 0)\n      set m = (SubtractInt n 1)\n      set $t1 = (Equal m 0)\n    else\n      set $t1 = false\n    set $t2 = $t1\n  return $t2\n", printed);
                }),
            (
                "Text interpolation becomes concat of text of",
                "fn f(n: Int, x: Float, ok: Bool, name: Text) -> Text {\n    return \"n={n} x={x} ok={ok} {name}!\"\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains(
                        "return (Concat \"n=\" (TextOf n) \" x=\" (TextOf x) \" ok=\" (TextOf ok) \" \" name \"!\")",
                        CoreKit.Printed(program, "f"));
                }),
            (
                "Conversions become primitives located at the method name",
                "fn f(n: Int) -> Int {\n    return (n.to_float() * 1.5).round()\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains("return (RoundToInt (MultiplyFloat (IntToFloat n) 1.5))", CoreKit.Printed(program, "f"));
                    var jump = (CoreJump)program.FindFunction("f")!.Body[0];
                    Check.Equal("round", program.Source.Text.Substring(jump.Value!.Span.Start, jump.Value.Span.Length), "span");
                }),
            (
                "Byte to int becomes a primitive",
                "fn f(b: Byte) -> Int {\n    return b.to_int() + 1\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains("return (AddInt (ByteToInt b) 1)", CoreKit.Printed(program, "f"));
                }),
            (
                "Negative literals are single constants",
                "fn f() -> Int {\n    let a = -9223372036854775808\n    let b = -2.5\n    let _ = b\n    return -a\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    CoreFunction f = program.FindFunction("f")!;
                    Check.True(f.Body[0] is CoreSet { Value: CoreConstant { Value: long.MinValue } }, "smallest Int is a constant");
                    Check.True(f.Body[1] is CoreSet { Value: CoreConstant { Value: -2.5 } }, "negative decimal is a constant");
                    Check.Contains("return (NegateInt a)", CorePrinter.Print(f));
                }),
            (
                "Assert becomes a check with its source text",
                "    let n = 2\n    assert n + 1 == 3",
                static text => CoreKit.LowerMain(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    var check = (CoreCheck)main.Body[1];
                    Check.Equal(CoreCheckKind.Assert, check.Kind, "kind");
                    Check.Equal("n + 1 == 3", check.Description, "description");
                }),
            (
                "Earlier operands are saved before a later operand runs statements",
                "fn g() -> Int {\n    return 1\n}\n\nfn h(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn f(c: Bool) -> Int {\n    return h(g(), if c {\n        let y = g()\n        y\n    } else {\n        0\n    })\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    Check.Contains(
                        "  set $t2 = (call g)\n  if c\n    set y = (call g)\n    set $t1 = y\n  else\n    set $t1 = 0\n  return (call h $t2 $t1)\n",
                        CoreKit.Printed(program, "f"));
                }),
            (
                "Let underscore evaluates and drops the value",
                "fn g() -> Int {\n    return 1\n}\n\nfn main() {\n    let _ = g()\n}\n",
                static text => CoreKit.Lower(text),
                static program =>
                {
                    CoreFunction main = program.Main!;
                    Check.True(main.Body[0] is CoreDo { Value: CoreCall { Function: "g" } }, "let _ is a Do of the call");
                    Check.Equal(0, main.Locals.Count, "no local is declared");
                }),
        ];
        FunctionRows.Run(
            loweredSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Tests are lowered as test functions",
                static async cancellationToken =>
                {
                    CoreProgram program = CoreKit.Lower(await CoreKit.SampleAsync("factorial", cancellationToken).ConfigureAwait(false));
                    Check.SameItems(["factorial", "main"], program.Functions.Select(f => f.Name), "functions");
                    CoreFunction test = program.FindTest("small factorials")!;
                    Check.Equal(CoreFunctionKind.Test, test.Kind, "kind");
                    Check.Equal(2, test.Body.Count(s => s is CoreCheck), "two checks");
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Action Verify)[] scenarios =
        [
            (
                "Function parameters and let become locals and set",
                static () =>
                {
                    CoreProgram program = CoreKit.Lower("fn add(a: Int, b: Int) -> Int {\n    let c = a + b\n    return c\n}\n");
                    CoreFunction add = program.FindFunction("add")!;
                    Check.Equal(2, add.Parameters.Count, "parameters");
                    Check.SameItems(["a", "b", "c"], add.Locals.Select(l => l.Name), "locals, parameters first");
                    Check.Equal(CoreLocalKind.Let, add.Locals[2].Kind, "c is a let local");
                    Check.Equal(
                        "fn add(a: Int, b: Int) -> Int\n  local let c: Int\n  set c = (AddInt a b)\n  return c\n",
                        CorePrinter.Print(add),
                        "core form");
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }
}
