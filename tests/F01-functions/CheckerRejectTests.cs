using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Functions;

internal static class CheckerRejectTests
{
    internal static Task Rejected_programs_and_diagnostics(CancellationToken cancellationToken)
    {
        (string Label, string Source, bool IsBody, DiagnosticCodeInfo Code, Action<Diagnostic>? CheckDetails)[] rejections =
        [
            (
                "Type mismatch on return and let type",
                "fn f() -> Int {\n    return true\n}\n",
                false,
                DiagnosticCodes.TypeMismatch,
                static _ =>
                {
                    BodyRejectedWith("let t: Text = 5", DiagnosticCodes.TypeMismatch);
                }),
            (
                "Condition must be bool",
                "let n = 3\nwhile n {\n}",
                true,
                DiagnosticCodes.TypeMismatch,
                static d =>
                {
                    Check.Contains("condition of 'while' must be a Bool", d.Message);
                    BodyRejectedWith("if 1 {\n}", DiagnosticCodes.TypeMismatch);
                }),
            (
                "Mixed numbers in a let type suggest to float with brackets",
                "let a = 2\nlet x: Float = a + 1",
                true,
                DiagnosticCodes.IntAndFloatMixed,
                static d =>
                {
                    Check.Contains("(a + 1).to_float()", d.Fixes.Single().Title);
                    Check.Equal(2, d.Fixes.Single().Edits.Count, "brackets are added around the sum");
                    BodyRejectedWith("let a = 2\nlet b = 2.5\nlet c = a < b", DiagnosticCodes.IntAndFloatMixed);
                }),
            (
                "Unknown function suggests print",
                "prnt(\"hi\")",
                true,
                DiagnosticCodes.UnknownName,
                static d =>
                {
                    Check.Contains("'print'", d.Message);
                }),
            (
                "Unknown name with two close names offers no fix",
                "let cat = 1\nlet car = 2\nlet x = cap",
                true,
                DiagnosticCodes.UnknownName,
                static d =>
                {
                    Check.Contains("'car', 'cat'", d.Message);
                    Check.Equal(0, d.Fixes.Count, "no fix when two names are equally close");
                }),
            (
                "Name is unknown before its let",
                "let x = y\nlet y = 1",
                true,
                DiagnosticCodes.UnknownName,
                static _ =>
                {
                    BodyRejectedWith("if true {\n    let inner = 1\n}\nlet x = inner", DiagnosticCodes.UnknownName);
                }),
            (
                "Unknown type suggests the built in",
                "fn f(n: Itn) {\n}\n",
                false,
                DiagnosticCodes.UnknownType,
                static d =>
                {
                    Check.Contains("'Int'", d.Message);
                }),
            (
                "Missing return in a nested if else branch",
                "fn pick(a: Bool, b: Bool) -> Int {\n    if a {\n        if b {\n            return 1\n        } else {\n            print(\"no\")\n        }\n    } else {\n        return 3\n    }\n}\n",
                false,
                DiagnosticCodes.MissingReturn,
                null),
            (
                "Missing return after a loop",
                "fn f() -> Int {\n    while true {\n        return 1\n    }\n}\n",
                false,
                DiagnosticCodes.MissingReturn,
                null),
            ("Unused value that is not a call", "let a = 1\na + 1", true, DiagnosticCodes.UnusedResult, null),
            (
                "Duplicate function names the first one",
                "fn f() {\n}\nfn f(n: Int) {\n}\n",
                false,
                DiagnosticCodes.FunctionDeclaredTwice,
                static d =>
                {
                    Check.Equal(3, d.Location.Start.Line);
                    Check.Equal(1, d.Related.Single().Location.Start.Line);
                    RejectedWith("fn print(t: Text) {\n}\n", DiagnosticCodes.FunctionDeclaredTwice);
                }),
            (
                "Shadowing inside a function is refused",
                "fn f(n: Int) {\n    if true {\n        let n = 2\n    }\n}\n",
                false,
                DiagnosticCodes.NameAlreadyUsed,
                static _ =>
                {
                    BodyRejectedWith("let x = 1\nfor x in 0..3 {\n}", DiagnosticCodes.NameAlreadyUsed);
                    RejectedWith("fn g(a: Int, a: Int) {\n}\n", DiagnosticCodes.NameAlreadyUsed);
                    RejectedWith("fn total() {\n}\nfn main() {\n    let total = 1\n}\n", DiagnosticCodes.NameAlreadyUsed);
                }),
            (
                "Parameters and loop values cannot be changed",
                "fn f(n: Int) {\n    n = 2\n}\n",
                false,
                DiagnosticCodes.CannotChange,
                static d =>
                {
                    Check.Equal(0, d.Fixes.Count, "no fix for a parameter");
                    BodyRejectedWith("for i in 0..3 {\n    i += 1\n}", DiagnosticCodes.CannotChange);
                }),
            ("Assigning a different type to a var", "var name = \"a\"\nname = 3", true, DiagnosticCodes.TypeMismatch, null),
            (
                "Wrong argument count",
                "fn add(a: Int, b: Int) -> Int {\n    return a + b\n}\nfn main() {\n    let x = add(1)\n}\n",
                false,
                DiagnosticCodes.WrongArgumentCount,
                static d =>
                {
                    Check.Contains("'add' takes 2 arguments (a: Int, b: Int), but this call gives 1", d.Message);
                }),
            ("Calling a value is not a call", "let n = 1\nlet m = n(2)", true, DiagnosticCodes.NotAFunction, null),
            (
                "Operators need the right types",
                "let t = \"a\" + \"b\"",
                true,
                DiagnosticCodes.OperatorNotForType,
                static d =>
                {
                    Check.Contains("Text is not joined with '+'", d.Message);
                    BodyRejectedWith("let b = 1 and true", DiagnosticCodes.OperatorNotForType);
                    BodyRejectedWith("let b = not 3", DiagnosticCodes.OperatorNotForType);
                    BodyRejectedWith("let b = true < false", DiagnosticCodes.OperatorNotForType);
                    BodyRejectedWith("let b = true & false", DiagnosticCodes.OperatorNotForType);
                }),
            ("Equality needs the same type", "let b = 1 == \"1\"", true, DiagnosticCodes.TypeMismatch, null),
            (
                "If branches must agree and need an else",
                "let x = if true {\n    1\n} else {\n    \"one\"\n}",
                true,
                DiagnosticCodes.TypeMismatch,
                static _ =>
                {
                    BodyRejectedWith("let x = if true {\n    1\n}", DiagnosticCodes.IfWithoutElseHasNoValue);
                }),
            ("Print takes text", "print(42)", true, DiagnosticCodes.TypeMismatch, null),
            (
                "Capitalised function and value names are reported once",
                "fn Double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let x = Double(2)\n    print(\"{x}\")\n}\n",
                false,
                DiagnosticCodes.NameStyle,
                static d =>
                {
                    Check.Equal("Double", Underlined(d));
                    BodyRejectedWith("let Total = 1\nprint(\"{Total}\")", DiagnosticCodes.NameStyle);
                }),
            ("Break outside a loop", "break", true, DiagnosticCodes.OutsideLoop, null),
            (
                "Unknown name does not cascade",
                "let x = missing + 1\nlet y = x * 2.0\nprint(\"{y}\")",
                true,
                DiagnosticCodes.UnknownName,
                null),
            (
                "Later feature constructs give exactly one diagnostic",
                "let p = Point(x: 1)\nprint(p)",
                true,
                DiagnosticCodes.UnknownName,
                static _ =>
                {
                    BodyRejectedWith("let n = 3\nlet m = n.length", DiagnosticCodes.NotYetSupported);
                    RejectedWith("fn f(xs: Map<Int, Int>) -> Int {\n    var t = 0\n    for x in xs {\n        t += x\n    }\n    return t\n}\n", DiagnosticCodes.NotYetSupported);
                    Accepted(CheckText("fn f(xs: Map<Int, Int>) {\n    for (k, v) in xs { print(\"{k} {v}\") }\n}\n"));
                    Accepted(CheckText("fn f(xs: List<Int>) -> Int {\n    return match xs {\n        _ => 1\n    }\n}\n"));
                    Accepted(CheckText("fn main() {\n    let xs: Set<Int> = Set([1, 2, 3])\n    let y = xs\n    print(\"{y}\")\n}\n"));
                }),
            (
                "For over a plain value is refused",
                "let n = 5\nfor x in n {\n}",
                true,
                DiagnosticCodes.CannotLoopOver,
                static d =>
                {
                    Check.Contains("a range 'a..b', a list, a set or a sequence", d.Message);
                }),
        ];
        FunctionRows.Run(
            rejections,
            static row => row.Label,
            static row =>
        {
            Diagnostic diagnostic = row.IsBody
                ? BodyRejectedWith(row.Source, row.Code)
                : RejectedWith(row.Source, row.Code);
            row.CheckDetails?.Invoke(diagnostic);
        },
            cancellationToken);

        (string Label, string Source, Func<string, CheckedFile> Read, Action<CheckedFile> Verify)[] checkedSources =
        [
            (
                "Missing return before a final value offers a safe fix",
                "fn double(n: Int) -> Int {\n    n * 2\n}\n",
                CheckText,
                static file =>
                {
                    Diagnostic d = Only(file, DiagnosticCodes.MissingReturn);
                    Check.True(d.Fixes.Single().IsMachineSafe, "adding return is safe when the type fits");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "Assigning to a let offers var as a safe fix",
                "let count = 0\ncount = 1\ncount += 2",
                CheckBody,
                static file =>
                {
                    Check.Equal("AGNI2008", Codes(file), "a let changed in two places is one error at the first change (D-295)");
                    Check.True(file.Diagnostics[0].Fixes.Single().IsMachineSafe, "let to var is safe");
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
            (
                "Wrong argument label has a safe fix",
                "fn f(count: Int) {\n}\nfn main() {\n    f(amount: 3)\n}\n",
                CheckText,
                static file =>
                {
                    Only(file, DiagnosticCodes.ArgumentNameMismatch);
                    Accepted(CheckText(ApplySafeFixes(file)));
                }),
        ];
        FunctionRows.Run(
            checkedSources,
            static row => row.Label,
            static row => row.Verify(row.Read(row.Source)),
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Every checker code is registered in range",
                static () =>
                {
                    DiagnosticCodeInfo[] mine = [.. DiagnosticCodes.All.Where(c => string.CompareOrdinal(c.Code, "AGNI2001") >= 0 && string.CompareOrdinal(c.Code, "AGNI2099") <= 0)];
                    Check.Equal(27, mine.Length, "checker codes");
                    Check.Equal(0, DiagnosticCodes.Check(DiagnosticCodes.All).Count, "registry is well formed");
                }),
        ];
        FunctionRows.Run(
            scenarios,
            static row => row.Label,
            static row => row.Verify(),
            cancellationToken);

        return Task.CompletedTask;
    }

    internal static Task CheckSmokeRowsAsync(CancellationToken cancellationToken)
    {
        (string Label, string Source, bool IsBody, DiagnosticCodeInfo Code, Action<Diagnostic>? CheckDetails)[] rejections =
        [
            (
                "Type mismatch on an argument",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    let x = double(\"two\")\n}\n",
                false,
                DiagnosticCodes.TypeMismatch,
                static d =>
                {
                    Check.Equal("\"two\"", Underlined(d));
                    Check.Contains("Parameter 'n' of 'double' is Int, but this is Text", d.Message);
                }),
            (
                "Int plus float is rejected with both conversions",
                "fn f(count: Int, price: Float) -> Float {\n    return count * price\n}\n",
                false,
                DiagnosticCodes.IntAndFloatMixed,
                static d =>
                {
                    Check.Equal("*", Underlined(d));
                    Check.Equal(2, d.Fixes.Count, "two fixes");
                    Check.Contains("count.to_float()", d.Fixes[0].Title);
                    Check.Contains("price.round()", d.Fixes[1].Title);
                    Check.True(d.Fixes.All(f => !f.IsMachineSafe), "a conversion changes meaning, so it is never machine-safe");
                }),
            (
                "Missing return after if without else",
                "fn sign(n: Int) -> Int {\n    if n < 0 {\n        return -1\n    }\n}\n",
                false,
                DiagnosticCodes.MissingReturn,
                static d =>
                {
                    Check.Equal("sign", Underlined(d));
                    Check.Contains("Function 'sign' says it gives back Int", d.Message);
                }),
            (
                "Unused result of a call",
                "fn double(n: Int) -> Int {\n    return n * 2\n}\nfn main() {\n    double(4)\n}\n",
                false,
                DiagnosticCodes.UnusedResult,
                static d =>
                {
                    Check.Equal("double(4)", Underlined(d));
                    Check.Contains("The result of 'double' (Int) is not used", d.Message);
                    Check.Equal("let _ = ", d.Fixes.Single().Edits.Single().Replacement, "the fix writes 'let _ = ' in front");
                    Check.True(!d.Fixes.Single().IsMachineSafe, "'let _ = ' is only suggested; 'return' or something else may be meant (D-294)");
                }),
        ];
        FunctionRows.Run(
            rejections,
            static row => row.Label,
            static row =>
        {
            Diagnostic diagnostic = row.IsBody
                ? BodyRejectedWith(row.Source, row.Code)
                : RejectedWith(row.Source, row.Code);
            row.CheckDetails?.Invoke(diagnostic);
        },
            cancellationToken);

        (string Label, Action Verify)[] scenarios =
        [
            (
                "Unknown name suggests the close one with a safe fix",
                static () =>
                {
                    CheckedFile file = CheckText("fn f(total: Int) -> Int {\n    return totl + 1\n}\n");
                    Diagnostic d = Only(file, DiagnosticCodes.UnknownName);
                    Check.Equal("totl", Underlined(d));
                    Check.Contains("Did you mean 'total'?", d.Message);
                    Check.True(d.Fixes.Single().IsMachineSafe, "one very close name is machine-safe");
                    string fixedText = ApplySafeFixes(file);
                    Accepted(CheckText(fixedText));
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
