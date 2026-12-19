using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision290Tests
{
    private const string SimpleSmall = "type Small = Int where value >= 1 and value <= 9\n\n";

    private const string Helper = "fn small(n: Int) -> Bool {\n    if n > 9 {\n        return false\n    }\n    return n >= 1\n}\n\ntype Small = Int where small(value)\n\n";

    private const string Bump = "fn bump(mut x: Small) {\n    x = 2\n}\n\n";

    private const string Name = "type Name = Text where value != \"\"\n\nfn rename(mut n: Name) {\n    n = \"bo\"\n}\n\n";

    [Test]
    private static async Task Inferred_variables_follow_the_rules_that_can_be_decided(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> Check)[] cases =
        [
            ("inferred types", Inferred_type_depends_on_whether_the_rule_can_be_decided),
            ("runtime assignments", Assignments_in_inferred_variables_run_with_the_inferred_type),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, row.Check, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Inferred_type_depends_on_whether_the_rule_can_be_decided(CancellationToken cancellationToken)
    {
        const string Word = "fn filled(t: Text) -> Bool {\n    if t == \"\" {\n        return false\n    }\n    return true\n}\n\ntype Word = Text where filled(value)\n\nfn redo(mut w: Word) {\n    w = \"x\"\n}\n\n";
        DiagnosticCase[] cases =
        [
            new("undecidable number passed to mut",
                Helper + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch),
            new("undecidable number keeps plain value",
                Helper + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 40\n    print(\"{y}\")\n}\n"),
            new("existing range assignment",
                Helper + Bump + "fn main() {\n    let s: Small = 3\n    let t: Small = 5\n    var y = s\n    y = t\n    bump(mut y)\n}\n"),
            new("fitting text",
                Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"eve\"\n    rename(mut n)\n    print(n)\n}\n"),
            new("empty text",
                Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"\"\n    print(n)\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "does not fit Name"),
            new("undecidable text passed to mut",
                Word + "fn main() {\n    let a: Word = \"ana\"\n    var w = a\n    w = \"eve\"\n    redo(mut w)\n}\n", DiagnosticCodes.TypeMismatch),
            new("undecidable text keeps plain value",
                Word + "fn main() {\n    let a: Word = \"ana\"\n    var w = a\n    w = \"\"\n    print(w)\n}\n"),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    private static async Task Assignments_in_inferred_variables_run_with_the_inferred_type(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("d290plain",
                Helper + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 40\n    print(\"{y}\")\n}\n",
                "40\n"),
            ("d290text",
                Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"eve\"\n    print(n)\n    rename(mut n)\n    print(n)\n}\n",
                "eve\nbo\n"),
            ("d282written",
                SimpleSmall + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    print(\"{y}\")\n    bump(mut y)\n    print(\"{y}\")\n}\n",
                "4\n2\n"),
            ("d278nested",
                SimpleSmall + "fn main() {\n    let s: Small = 3\n    let n = 0\n    let xs = [[s], [n]]\n    let m = [\"a\": [s], \"b\": [n]]\n"
                    + "    let ys = if n > 1 { [s] } else { [n] }\n    print(\"{xs} {m} {ys}\")\n}\n",
                "[[3], [0]] [\"a\": [3], \"b\": [0]] [0]\n"),
            ("d279plain",
                SimpleSmall + "fn main() {\n    let s: Small = 3\n    let n = 0\n    var a = s\n    var b = s\n    b = a\n    a = n\n    b = a\n    print(\"{a} {b}\")\n}\n",
                "0 0\n"),
        ];

        foreach (var row in cases)
        {
            await RunsAsync(row.Name, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
        }
    }
}
