using Agni.TestRunner;
using Agni.Diagnostics;
using Agni.Syntax;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Collections.CollectionsKit;

namespace Agni.Tests.Collections;

internal static class MapLoopAndSetChangeTests
{
    [Test]
    private static Task Order(CancellationToken cancellationToken) =>
        RunsAsync("order", WithMain("let m = [2: 20, 1: 10]\nfor (k, v) in m { print(\"{k} {v}\") }"), "2 20\n1 10\n", cancellationToken);

    [Test]
    private static Task Snapshot(CancellationToken cancellationToken) =>
        RunsAsync("snapshot", WithMain("var m = [1: 10, 2: 20]\nfor (k, v) in m {\n mut m.set(2, 99)\n mut m.set(3, 30)\n print(\"{k} {v}\")\n}"), "1 10\n2 20\n", cancellationToken);

    [Test]
    private static Task Nested(CancellationToken cancellationToken) =>
        RunsAsync("nested", WithMain("for (k, v) in [1: 2] {\n for (a, b) in [3: 4] { print(\"{k} {v} {a} {b}\") }\n}"), "1 2 3 4\n", cancellationToken);

    [Test]
    private static Task Break(CancellationToken cancellationToken) =>
        RunsAsync("break", WithMain("for (k, v) in [1: 2, 3: 4] {\n print(\"{k} {v}\")\n break\n}"), "1 2\n", cancellationToken);

    [Test]
    private static Task Empty(CancellationToken cancellationToken) =>
        RunsAsync("empty", WithMain("let m: Map<Int, Int> = [:]\nfor (k, v) in m { print(\"{k} {v}\") }"), "", cancellationToken);

    [Test]
    private static Task Add(CancellationToken cancellationToken) =>
        RunsAsync("add", WithMain("var s = Set([1])\nmut s.add(2)\nprint(\"{s}\")"), "Set([1, 2])\n", cancellationToken);

    [Test]
    private static Task Duplicate(CancellationToken cancellationToken) =>
        RunsAsync("duplicate", WithMain("var s = Set([1])\nmut s.add(1)\nprint(\"{s}\")"), "Set([1])\n", cancellationToken);

    [Test]
    private static Task Remove(CancellationToken cancellationToken) =>
        RunsAsync("remove", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nprint(\"{s}\")"), "Set([2])\n", cancellationToken);

    [Test]
    private static Task Missing(CancellationToken cancellationToken) =>
        RunsAsync("missing", WithMain("var s = Set([1])\nmut s.remove(2)\nprint(\"{s}\")"), "Set([1])\n", cancellationToken);

    [Test]
    private static Task Readd(CancellationToken cancellationToken) =>
        RunsAsync("readd", WithMain("var s = Set([1, 2])\nmut s.remove(1)\nmut s.add(1)\nprint(\"{s}\")"), "Set([2, 1])\n", cancellationToken);

    [Test]
    private static Task CopyAdd(CancellationToken cancellationToken) =>
        RunsAsync("copyadd", WithMain("var s = Set([1])\nlet t = s\nmut s.add(2)\nprint(\"{t}\")"), "Set([1])\n", cancellationToken);

    [Test]
    private static Task CopyRemove(CancellationToken cancellationToken) =>
        RunsAsync("copyremove", WithMain("var s = Set([1])\nlet t = s\nmut s.remove(1)\nprint(\"{t}\")"), "Set([1])\n", cancellationToken);

    [Test]
    private static async Task PairList(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("for (k, v) in [1] { print(\"{k} {v}\") }", DiagnosticCodes.CannotLoopOver);
    }

    [Test]
    private static async Task OneName(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("for k in [1: 2] { print(\"{k}\") }", DiagnosticCodes.NotYetSupported);
    }

    [Test]
    private static async Task MissingAdd(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("var s = Set([1])\ns.add(2)", DiagnosticCodes.MutMissingAtCall);
    }

    [Test]
    private static async Task MissingRemove(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("var s = Set([1])\ns.remove(2)", DiagnosticCodes.MutMissingAtCall);
    }

    [Test]
    private static async Task LetAdd(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let s = Set([1])\nmut s.add(2)", DiagnosticCodes.CannotChange);
    }

    [Test]
    private static async Task LetRemove(CancellationToken cancellationToken)
    {
        await Task.Yield();
        BodyRejectedWith("let s = Set([1])\nmut s.remove(2)", DiagnosticCodes.CannotChange);
    }

    [Test]
    private static async Task Formatting(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var result = Formatter.FormatText(WithMain("for (k,v) in [1: 2] { print(k) }"));
        Check.True(result.IsFormatted, "format succeeds");
        Check.Contains("for (k, v) in", result.Text);
    }

    [Test]
    private static Task Return(CancellationToken cancellationToken) =>
        RunsAsync("mapreturn", "fn f() -> Int {\n for (k, v) in [1: 2] { return k + v }\n return 0\n}\n" + WithMain("print(\"{f()}\")"), "3\n", cancellationToken);
}
