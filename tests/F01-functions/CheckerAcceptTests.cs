using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CheckerAcceptTests
{
    [Test]
    private static Task Checker_acceptance_rejection_and_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("accepted programs and resolved symbols", Accepted_programs_and_resolved_symbols),
                ("rejected programs and diagnostics", CheckerRejectTests.Rejected_programs_and_diagnostics),
                ("checker language rules and fixes", RulesCheckerTests.Checker_language_rules_and_fixes),
            ],
            cancellationToken);

    private static async Task Accepted_programs_and_resolved_symbols(CancellationToken cancellationToken)
    {
        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "Arithmetic on ints and floats is typed",
                "fn area(width: Float, height: Float) -> Float {\n    return width * height / 2.0\n}\n"
                    + "fn rest(a: Int, b: Int) -> Int {\n    return (a + b) % 7 - -a\n}\n"
                    + "fn main() {\n    let x = area(2.0, 3.0)\n    let y = rest(1, 2)\n    print(\"{x} {y}\")\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    SyntaxNode let = FirstOf(file, SyntaxKind.LetStatement);
                    Check.Equal(AgniType.FloatType, file.SymbolOf(let)!.Type);
                }),
            (
                "Text interpolation takes every simple type",
                "fn show(i: Int, f: Float, b: Bool, t: Text, y: Byte) -> Text {\n    return \"{i} {f} {b} {t} {y}\"\n}\n",
                CheckText,
                Accepted),
            (
                "If as a value takes the branch type",
                "fn sign(n: Int) -> Text {\n    let word = if n < 0 {\n        \"minus\"\n    } else if n == 0 {\n        \"zero\"\n    } else {\n        \"plus\"\n    }\n    return word\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    Check.Equal(AgniType.Text, file.TypeOf(FirstOf(file, SyntaxKind.IfExpression)));
                }),
            (
                "While loop with var and compound assignment",
                "fn sum_to(n: Int) -> Int {\n    var total = 0\n    var i = 1\n    while i <= n {\n        total += i\n        i = i + 1\n        if total > 1000 {\n            break\n        }\n    }\n    return total\n}\n",
                CheckText,
                Accepted),
            (
                "For over a range gives an int",
                "var total = 0\nfor i in 0..10 {\n    if i % 2 == 0 {\n        continue\n    }\n    total += i\n}\nprint(\"{total}\")",
                CheckBody,
                static file =>
                {
                    Accepted(file);
                    SyntaxNode loop = FirstOf(file, SyntaxKind.ForStatement);
                    Check.True(file.SymbolOf(loop) is LocalSymbol { Kind: SymbolKind.LoopValue } value && value.Type == AgniType.IntType, "loop value is an Int");
                }),
            (
                "Recursion and calls in any order",
                "fn main() {\n    print(\"{factorial(5)}\")\n}\n"
                    + "fn factorial(n: Int) -> Int {\n    if n <= 1 {\n        return 1\n    }\n    return n * factorial(n - 1)\n}\n",
                CheckText,
                Accepted),
            (
                "Final if else where every branch returns counts as return",
                "fn pick(a: Bool, b: Bool) -> Int {\n    if a {\n        if b {\n            return 1\n        } else {\n            return 2\n        }\n    } else if b {\n        return 3\n    } else {\n        return 4\n    }\n}\n",
                CheckText,
                Accepted),
            (
                "Bool logic and comparisons",
                "fn check(a: Int, b: Int, t: Text, x: Float) -> Bool {\n    return not (a < b) or (t == \"yes\" and x >= 0.5) or a != b\n}\n",
                CheckText,
                Accepted),
            (
                "Bit operators work on ints",
                "fn bits(a: Int) -> Int {\n    return (a & 0xFF) | (a ^ 0b1010) | (a << 2) | (a >> 1) | ~a\n}\n",
                CheckText,
                Accepted),
            (
                "Written conversions make mixed numbers fit",
                "fn half(n: Int) -> Int {\n    let f = n.to_float() / 2.0\n    return f.round()\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    SyntaxNode call = file.Tree.Root.DescendantNodesAndSelf().First(n => n.Kind == SyntaxKind.CallExpression);
                    Check.Equal(BuiltIns.ToFloat, file.SymbolOf(call));
                }),
            (
                "Names resolve to their declarations",
                "fn twice(n: Int) -> Int {\n    let m = n\n    return m + m\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    SyntaxNode[] names = [.. file.Tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.NameExpression)];
                    Check.True(file.SymbolOf(names[0]) is ParameterSymbol { Name: "n" }, "n is the parameter");
                    Check.True(file.SymbolOf(names[1]) is LocalSymbol { Name: "m", Kind: SymbolKind.LetValue }, "m is the let value");
                }),
            (
                "Public function and parameter markers are recorded",
                IntentLine + "pub fn keep(mut a: Int, owned b: Text, c: Bool) {\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    FunctionSymbol keep = file.Functions[0];
                    Check.True(keep.IsPublic, "pub is recorded");
                    Check.Equal("Mut,Owned,None", string.Join(",", keep.Parameters.Select(p => p.Marker)));
                    Check.Equal("(Int, Text, Bool) -> Nothing", keep.Signature.ToString());
                }),
            (
                "Same name in sibling blocks is not shadowing",
                "if true {\n    let x = 1\n    print(\"{x}\")\n} else {\n    let x = 2\n    print(\"{x}\")\n}",
                CheckBody,
                Accepted),
            (
                "Test block with assert is checked",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\ntest \"doubles\" {\n    assert double(2) == 4\n}\n",
                CheckText,
                static file =>
                {
                    Accepted(file);
                    Check.Equal("doubles", file.Tests.Single().Name);
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Clamp sample with its range type and promises is accepted",
                static async cancellationToken =>
                {
                    CheckedFile file = CheckText(await SampleAsync("clamp", cancellationToken).ConfigureAwait(false));
                    Accepted(file);
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }

    internal static async Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Verify)[] scenarios =
        [
            (
                "Fizz sample is accepted with resolved calls",
                static async cancellationToken =>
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
                }),
        ];
        await FunctionRows.RunAsync(
            scenarios,
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken).ConfigureAwait(false);
    }
}
