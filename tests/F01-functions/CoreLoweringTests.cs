using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CoreLoweringTests
{
    [Test(Smoke = true)]
    private static Task Function_parameters_and_let_become_locals_and_set(CancellationToken cancellationToken)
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
        return Task.CompletedTask;
    }

    [Test]
    private static Task Var_and_compound_assignment_become_set_with_checked_operation(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.LowerMain("    var x = 1\n    x += 2\n    x = x * 3");
        CoreFunction main = program.Main!;
        Check.Equal(CoreLocalKind.Var, main.Locals[0].Kind, "x is a var");
        Check.True(main.Locals[0].IsChangeable, "a var can change");
        Check.Contains("set x = (AddInt x 2)", CorePrinter.Print(main));
        Check.Contains("set x = (MultiplyInt x 3)", CorePrinter.Print(main));
        var add = (CorePrimitive)((CoreSet)main.Body[1]).Value;
        Check.Equal("+=", program.Source.Text.Substring(add.Span.Start, add.Span.Length), "the operation's span is the operator");
        return Task.CompletedTask;
    }

    [Test]
    private static Task A_function_that_gives_nothing_ends_with_an_explicit_return(CancellationToken cancellationToken)
    {
        CoreFunction main = CoreKit.LowerMain("    print(\"hi\")").Main!;
        Check.Equal(CoreType.Nothing, main.ReturnType, "return type");
        Check.True(main.Body[^1] is CoreJump { Kind: CoreJumpKind.Return, Value: null }, "last statement is return");
        Check.True(main.Body[0] is CoreDo { Value: CorePrimitive { Operation: CoreOperation.Print } }, "print is a Do of Print");
        return Task.CompletedTask;
    }

    [Test]
    private static Task If_else_if_chain_becomes_nested_if_statements(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(
            "fn f(n: Int) {\n    if n < 0 {\n        print(\"a\")\n    } else if n == 0 {\n        print(\"b\")\n    } else {\n        print(\"c\")\n    }\n}\n");
        Check.Equal(
            "fn f(n: Int) -> Nothing\n  if (Less n 0)\n    do (Print \"a\")\n  else\n    if (Equal n 0)\n      do (Print \"b\")\n    else\n      do (Print \"c\")\n  return\n",
            CoreKit.Printed(program, "f"),
            "core form");
        return Task.CompletedTask;
    }

    [Test]
    private static Task If_value_with_plain_branches_becomes_choose(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(n: Int) -> Int {\n    return if n < 0 { 0 - n } else if n == 0 { 1 } else { n }\n}\n");
        Check.Equal(
            "fn f(n: Int) -> Int\n  return (choose (Less n 0) (SubtractInt 0 n) (choose (Equal n 0) 1 n))\n",
            CoreKit.Printed(program, "f"),
            "core form");
        return Task.CompletedTask;
    }

    [Test]
    private static Task If_value_with_statements_uses_a_temporary(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(
            "fn f(n: Int) -> Int {\n    let x = if n > 0 {\n        let d = n * 2\n        d + 1\n    } else {\n        0\n    }\n    return x\n}\n");
        Check.Equal(
            "fn f(n: Int) -> Int\n  local let d: Int\n  local temporary $t1: Int\n  local let x: Int\n  if (Greater n 0)\n    set d = (MultiplyInt n 2)\n    set $t1 = (AddInt d 1)\n  else\n    set $t1 = 0\n  set x = $t1\n  return x\n",
            CoreKit.Printed(program, "f"),
            "core form");
        return Task.CompletedTask;
    }

    [Test]
    private static Task If_value_with_a_returning_branch_jumps_out(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(n: Int) -> Int {\n    let x = if n < 0 {\n        return 0\n    } else {\n        n\n    }\n    return x\n}\n");
        Check.Contains("  if (Less n 0)\n    return 0\n  else\n    set $t1 = n\n  set x = $t1\n", CoreKit.Printed(program, "f"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task While_becomes_a_loop_with_its_condition(CancellationToken cancellationToken)
    {
        CoreFunction main = CoreKit.LowerMain("    var i = 0\n    while i < 3 {\n        i += 1\n    }").Main!;
        var loop = (CoreLoop)main.Body[1];
        Check.Equal(0, loop.Before.Count, "nothing before the test");
        Check.Equal(0, loop.Next.Count, "no next part");
        Check.Equal("(Less i 3)", CorePrinter.Print(loop.Condition), "condition");
        return Task.CompletedTask;
    }

    [Test]
    private static Task For_over_a_range_uses_a_counter_and_an_end(CancellationToken cancellationToken)
    {
        CoreFunction main = CoreKit.LowerMain("    for i in 1..4 {\n        print(\"{i}\")\n    }").Main!;
        Check.Equal(
            "fn main() -> Nothing\n  local temporary $t1: Int\n  local temporary $t2: Int\n  local loopvalue i: Int\n  set $t1 = 1\n  set $t2 = 4\n  loop #0\n    while (Less $t1 $t2)\n    set i = $t1\n    do (Print (TextOf i))\n    next\n      set $t1 = (AddInt $t1 1)\n  return\n",
            CorePrinter.Print(main),
            "core form");
        return Task.CompletedTask;
    }

    [Test]
    private static Task For_with_underscore_counts_with_a_hidden_counter_only(CancellationToken cancellationToken)
    {
        CheckedFile file = CoreKit.Checked("fn main() {\n    for _ in 0..3 {\n        print(\"hi\")\n    }\n}\n");
        if (file.HasErrors)
        {
            Check.SameItems(
                [DiagnosticCodes.UnderscoreNotAName.Code],
                file.AllDiagnostics.Select(d => d.Code),
                "this copy of the checker predates D-137 and refuses only the underscore");
            return Task.CompletedTask;
        }

        CoreFunction main = CoreLowering.Lower(file).Main!;
        Check.SameItems(["$t1", "$t2"], main.Locals.Select(l => l.Name), "only the hidden counter and end");
        var loop = (CoreLoop)main.Body[2];
        Check.True(loop.Body[0] is CoreDo, "the body starts with the print, no loop value is set");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Break_and_continue_name_the_innermost_loop(CancellationToken cancellationToken)
    {
        CoreFunction main = CoreKit.LowerMain(
            "    while true {\n        for i in 0..3 {\n            if i == 1 {\n                continue\n            }\n            break\n        }\n        break\n    }").Main!;
        string printed = CorePrinter.Print(main);
        Check.Contains("continue #1", printed);
        Check.Contains("break #1", printed);
        Check.Contains("break #0", printed);
        return Task.CompletedTask;
    }

    [Test]
    private static Task And_or_not_become_choose_and_not(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(a: Bool, b: Bool) -> Bool {\n    return a and not b or b\n}\n");
        Check.Contains("return (choose (choose a (Not b) false) true b)", CoreKit.Printed(program, "f"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task And_whose_right_side_needs_statements_keeps_short_circuit(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(
            "fn f(a: Bool, n: Int) -> Bool {\n    return a and if n > 0 {\n        let m = n - 1\n        m == 0\n    } else {\n        false\n    }\n}\n");
        string printed = CoreKit.Printed(program, "f");
        Check.Contains("  set $t2 = a\n  if $t2\n    if (Greater n 0)\n      set m = (SubtractInt n 1)\n      set $t1 = (Equal m 0)\n    else\n      set $t1 = false\n    set $t2 = $t1\n  return $t2\n", printed);
        return Task.CompletedTask;
    }

    [Test]
    private static Task Text_interpolation_becomes_concat_of_text_of(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(n: Int, x: Float, ok: Bool, name: Text) -> Text {\n    return \"n={n} x={x} ok={ok} {name}!\"\n}\n");
        Check.Contains(
            "return (Concat \"n=\" (TextOf n) \" x=\" (TextOf x) \" ok=\" (TextOf ok) \" \" name \"!\")",
            CoreKit.Printed(program, "f"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Conversions_become_primitives_located_at_the_method_name(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(n: Int) -> Int {\n    return (n.to_float() * 1.5).round()\n}\n");
        Check.Contains("return (RoundToInt (MultiplyFloat (IntToFloat n) 1.5))", CoreKit.Printed(program, "f"));
        var jump = (CoreJump)program.FindFunction("f")!.Body[0];
        Check.Equal("round", program.Source.Text.Substring(jump.Value!.Span.Start, jump.Value.Span.Length), "span");
        return Task.CompletedTask;
    }

    [Test]
    private static Task Byte_to_int_becomes_a_primitive(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f(b: Byte) -> Int {\n    return b.to_int() + 1\n}\n");
        Check.Contains("return (AddInt (ByteToInt b) 1)", CoreKit.Printed(program, "f"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Negative_literals_are_single_constants(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn f() -> Int {\n    let a = -9223372036854775808\n    let b = -2.5\n    let _ = b\n    return -a\n}\n");
        CoreFunction f = program.FindFunction("f")!;
        Check.True(f.Body[0] is CoreSet { Value: CoreConstant { Value: long.MinValue } }, "smallest Int is a constant");
        Check.True(f.Body[1] is CoreSet { Value: CoreConstant { Value: -2.5 } }, "negative decimal is a constant");
        Check.Contains("return (NegateInt a)", CorePrinter.Print(f));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Assert_becomes_a_check_with_its_source_text(CancellationToken cancellationToken)
    {
        CoreFunction main = CoreKit.LowerMain("    let n = 2\n    assert n + 1 == 3").Main!;
        var check = (CoreCheck)main.Body[1];
        Check.Equal(CoreCheckKind.Assert, check.Kind, "kind");
        Check.Equal("n + 1 == 3", check.Description, "description");
        return Task.CompletedTask;
    }

    [Test]
    private static async Task Tests_are_lowered_as_test_functions(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(await CoreKit.SampleAsync("factorial", cancellationToken).ConfigureAwait(false));
        Check.SameItems(["factorial", "main"], program.Functions.Select(f => f.Name), "functions");
        CoreFunction test = program.FindTest("small factorials")!;
        Check.Equal(CoreFunctionKind.Test, test.Kind, "kind");
        Check.Equal(2, test.Body.Count(s => s is CoreCheck), "two checks");
    }

    [Test]
    private static Task Earlier_operands_are_saved_before_a_later_operand_runs_statements(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(
            "fn g() -> Int {\n    return 1\n}\n\nfn h(a: Int, b: Int) -> Int {\n    return a + b\n}\n\nfn f(c: Bool) -> Int {\n    return h(g(), if c {\n        let y = g()\n        y\n    } else {\n        0\n    })\n}\n");
        Check.Contains(
            "  set $t2 = (call g)\n  if c\n    set y = (call g)\n    set $t1 = y\n  else\n    set $t1 = 0\n  return (call h $t2 $t1)\n",
            CoreKit.Printed(program, "f"));
        return Task.CompletedTask;
    }

    [Test]
    private static Task Let_underscore_evaluates_and_drops_the_value(CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower("fn g() -> Int {\n    return 1\n}\n\nfn main() {\n    let _ = g()\n}\n");
        CoreFunction main = program.Main!;
        Check.True(main.Body[0] is CoreDo { Value: CoreCall { Function: "g" } }, "let _ is a Do of the call");
        Check.Equal(0, main.Locals.Count, "no local is declared");
        return Task.CompletedTask;
    }

    [Test]
    private static Task A_file_with_errors_is_refused(CancellationToken cancellationToken)
    {
        CheckedFile file = CoreKit.Checked("fn main() {\n    let x: Int = true\n}\n");
        Check.True(file.HasErrors, "the file has an error");
        try
        {
            CoreLowering.Lower(file);
        }
        catch (ArgumentException refused)
        {
            Check.Contains("has errors", refused.Message);
            return Task.CompletedTask;
        }

        Check.Fail("lowering a file with errors must be refused");
        return Task.CompletedTask;
    }
}
