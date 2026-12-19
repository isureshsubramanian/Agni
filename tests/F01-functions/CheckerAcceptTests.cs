using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CheckerAcceptTests
{
    [Test(Smoke = true)]
    private static async Task Fizz_sample_is_accepted_with_resolved_calls(CancellationToken cancellationToken)
    {
        CheckedFile file = CheckText(await SampleAsync("fizz", cancellationToken).ConfigureAwait(false));
        Accepted(file);
        Check.Equal("fizz,main", string.Join(",", file.Functions.Select(f => f.Name)));
        Check.Equal(2, file.Tests.Count, "tests");
        Check.Equal("multiples of three and five", file.Tests[0].Name);
        Check.True(file.Main is { Parameters.Count: 0 }, "main is found");
        SyntaxNode printCall = file.Tree.Root.DescendantNodesAndSelf()
            .First(n => n.Kind == SyntaxKind.CallExpression && file.SymbolOf(n) == BuiltIns.Print);
        Check.Equal(AgniType.Nothing, file.TypeOf(printCall));
    }

    [Test]
    private static async Task Clamp_sample_reports_only_what_the_parser_already_reported(CancellationToken cancellationToken)
    {
        CheckedFile file = CheckText(await SampleAsync("clamp", cancellationToken).ConfigureAwait(false));
        Check.True(file.Tree.Diagnostics.Count > 0, "the parser reports the type rule and promises");
        Check.True(file.Tree.Diagnostics.All(d => d.Code == DiagnosticCodes.NotYetSupported.Code), "only not-yet-supported from the parser");
        Check.True(file.Diagnostics.Count == 0, "no follow-on errors from the checker:\n" + DiagnosticText.Format(file.Diagnostics));
    }

    [Test]
    private static async Task Arithmetic_on_ints_and_floats_is_typed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn area(width: Float, height: Float) -> Float {\n    return width * height / 2.0\n}\n"
            + "fn rest(a: Int, b: Int) -> Int {\n    return (a + b) % 7 - -a\n}\n"
            + "fn main() {\n    let x = area(2.0, 3.0)\n    let y = rest(1, 2)\n    print(\"{x} {y}\")\n}\n");
        Accepted(file);
        SyntaxNode let = FirstOf(file, SyntaxKind.LetStatement);
        Check.Equal(AgniType.FloatType, file.SymbolOf(let)!.Type);
    }

    [Test]
    private static async Task Text_interpolation_takes_every_simple_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn show(i: Int, f: Float, b: Bool, t: Text, y: Byte) -> Text {\n    return \"{i} {f} {b} {t} {y}\"\n}\n"));
    }

    [Test]
    private static async Task If_as_a_value_takes_the_branch_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn sign(n: Int) -> Text {\n    let word = if n < 0 {\n        \"minus\"\n    } else if n == 0 {\n        \"zero\"\n    } else {\n        \"plus\"\n    }\n    return word\n}\n");
        Accepted(file);
        Check.Equal(AgniType.Text, file.TypeOf(FirstOf(file, SyntaxKind.IfExpression)));
    }

    [Test]
    private static async Task While_loop_with_var_and_compound_assignment(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn sum_to(n: Int) -> Int {\n    var total = 0\n    var i = 1\n    while i <= n {\n        total += i\n        i = i + 1\n        if total > 1000 {\n            break\n        }\n    }\n    return total\n}\n"));
    }

    [Test]
    private static async Task For_over_a_range_gives_an_int(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("var total = 0\nfor i in 0..10 {\n    if i % 2 == 0 {\n        continue\n    }\n    total += i\n}\nprint(\"{total}\")");
        Accepted(file);
        SyntaxNode loop = FirstOf(file, SyntaxKind.ForStatement);
        Check.True(file.SymbolOf(loop) is LocalSymbol { Kind: SymbolKind.LoopValue } value && value.Type == AgniType.IntType, "loop value is an Int");
    }

    [Test]
    private static async Task Recursion_and_calls_in_any_order(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn main() {\n    print(\"{factorial(5)}\")\n}\n"
            + "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n"));
    }

    [Test]
    private static async Task Final_if_else_where_every_branch_returns_counts_as_return(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn pick(a: Bool, b: Bool) -> Int {\n    if a {\n        if b {\n            return 1\n        } else {\n            return 2\n        }\n    } else if b {\n        return 3\n    } else {\n        return 4\n    }\n}\n"));
    }

    [Test]
    private static async Task Bool_logic_and_comparisons(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(
            "fn check(a: Int, b: Int, t: Text, x: Float) -> Bool {\n    return not (a < b) or (t == \"yes\" and x >= 0.5) or a != b\n}\n"));
    }

    [Test]
    private static async Task Bit_operators_work_on_ints(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText("fn bits(a: Int) -> Int {\n    return (a & 0xFF) | (a ^ 0b1010) | (a << 2) | (a >> 1) | ~a\n}\n"));
    }

    [Test]
    private static async Task Written_conversions_make_mixed_numbers_fit(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn half(n: Int) -> Int {\n    let f = n.to_float() / 2.0\n    return f.round()\n}\n");
        Accepted(file);
        SyntaxNode call = file.Tree.Root.DescendantNodesAndSelf().First(n => n.Kind == SyntaxKind.CallExpression);
        Check.Equal(BuiltIns.ToFloat, file.SymbolOf(call));
    }

    [Test]
    private static async Task Names_resolve_to_their_declarations(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn twice(n: Int) -> Int {\n    let m = n\n    return m + m\n}\n");
        Accepted(file);
        SyntaxNode[] names = [.. file.Tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression)];
        Check.True(file.SymbolOf(names[0]) is ParameterSymbol { Name: "n" }, "n is the parameter");
        Check.True(file.SymbolOf(names[1]) is LocalSymbol { Name: "m", Kind: SymbolKind.LetValue }, "m is the let value");
    }

    [Test]
    private static async Task Public_function_and_parameter_markers_are_recorded(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("pub fn keep(mut a: Int, owned b: Text, c: Bool) {\n}\n");
        Accepted(file);
        FunctionSymbol keep = file.Functions[0];
        Check.True(keep.IsPublic, "pub is recorded");
        Check.Equal("Mut,Owned,None", string.Join(",", keep.Parameters.Select(p => p.Marker)));
        Check.Equal("(Int, Text, Bool) -> Nothing", keep.Signature.ToString());
    }

    [Test]
    private static async Task Same_name_in_sibling_blocks_is_not_shadowing(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckBody("if true {\n    let x = 1\n    print(\"{x}\")\n} else {\n    let x = 2\n    print(\"{x}\")\n}"));
    }

    [Test]
    private static async Task Test_block_with_assert_is_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn double(n: Int) -> Int {\n    return n * 2\n}\ntest \"doubles\" {\n    assert double(2) == 4\n}\n");
        Accepted(file);
        Check.Equal("doubles", file.Tests.Single().Name);
    }
}
