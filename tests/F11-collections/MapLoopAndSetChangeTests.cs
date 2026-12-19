using Agni.TestRunner;
using Agni.Diagnostics;
using Agni.Syntax;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Collections.CollectionsKit;

namespace Agni.Tests.Collections;

internal static class MapLoopAndSetChangeTests
{
    [Test]
    private static Task Map_loops_use_a_snapshot_and_support_control_flow(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("order", WithMain("let m = [2: 20, 1: 10]\nfor (k, v) in m { print(\"{k} {v}\") }"), "2 20\n1 10\n"),
            ("snapshot", WithMain("var m = [1: 10, 2: 20]\nfor (k, v) in m {\n mut m.set(2, 99)\n mut m.set(3, 30)\n print(\"{k} {v}\")\n}"), "1 10\n2 20\n"),
            ("nested", WithMain("for (k, v) in [1: 2] {\n for (a, b) in [3: 4] { print(\"{k} {v} {a} {b}\") }\n}"), "1 2 3 4\n"),
            ("break", WithMain("for (k, v) in [1: 2, 3: 4] {\n print(\"{k} {v}\")\n break\n}"), "1 2\n"),
            ("empty", WithMain("let m: Map<Int, Int> = [:]\nfor (k, v) in m { print(\"{k} {v}\") }"), ""),
            ("mapreturn", "fn f() -> Int {\n for (k, v) in [1: 2] { return k + v }\n return 0\n}\n" + WithMain("print(\"{f()}\")"), "3\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task Adding_and_removing_set_items_preserves_first_seen_order(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("add", WithMain("var s = Set([1])\nmut s.add(2)\nprint(\"{s}\")"), "Set([1, 2])\n"),
            ("duplicate", WithMain("var s = Set([1])\nmut s.add(1)\nprint(\"{s}\")"), "Set([1])\n"),
            ("remove", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nprint(\"{s}\")"), "Set([2])\n"),
            ("missing", WithMain("var s = Set([1])\nmut s.remove(2)\nprint(\"{s}\")"), "Set([1])\n"),
            ("readd", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nmut s.add(1)\nprint(\"{s}\")"), "Set([2, 1])\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static Task Sets_and_their_copies_keep_independent_values(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            ("copyadd", WithMain("var s = Set([1])\nlet t = s\nmut s.add(2)\nprint(\"{t}\")"), "Set([1])\n"),
            ("copyremove", WithMain("var s = Set([1])\nlet t = s\nmut s.remove(1)\nprint(\"{t}\")"), "Set([1])\n"),
            ("setcopy",
                "fn has_all(s: Set<Int>, xs: List<Int>) -> Bool {\n    for x in xs {\n        if not s.contains(x) {\n            return false\n        }\n    }\n    return true\n}\n\n"
                    + WithMain("    var xs = [1, 2]\n    let s = Set(xs)\n    mut xs.push(3)\n    print(\"{s.length} {s.contains(3)} {has_all(s, [2, 1])} {has_all(s, xs)}\")"),
                "2 false true false\n"),
        ];
        return RunRowsAsync(rows, cancellationToken);
    }

    [Test]
    private static async Task Loop_binding_shape_must_match_the_collection(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Body, DiagnosticCodeInfo Code)[] rows =
        [
            ("PairList", "for (k, v) in [1] { print(\"{k} {v}\") }", DiagnosticCodes.CannotLoopOver),
            ("OneName", "for k in [1: 2] { print(\"{k}\") }", DiagnosticCodes.NotYetSupported),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                BodyRejectedWith(row.Body, row.Code);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"[{row.Label}] {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Changing_a_set_requires_mut_and_a_var(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Body, DiagnosticCodeInfo Code)[] rows =
        [
            ("MissingAdd", "var s = Set([1])\ns.add(2)", DiagnosticCodes.MutMissingAtCall),
            ("MissingRemove", "var s = Set([1])\ns.remove(2)", DiagnosticCodes.MutMissingAtCall),
            ("LetAdd", "let s = Set([1])\nmut s.add(2)", DiagnosticCodes.CannotChange),
            ("LetRemove", "let s = Set([1])\nmut s.remove(2)", DiagnosticCodes.CannotChange),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                BodyRejectedWith(row.Body, row.Code);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"[{row.Label}] {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Formatting(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var result = Formatter.FormatText(WithMain("for (k,v) in [1: 2] { print(k) }"));
        Check.True(result.IsFormatted, "format succeeds");
        Check.Contains("for (k, v) in", result.Text);
    }
}
