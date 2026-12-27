using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Parallel;

internal static class ParallelCheckTests
{
    private const string Prelude =
        "record Order {\n    total: Int\n    note: Text\n}\n\n"
        + "fn add_line(mut order: Order, cents: Int) {\n    order.total += cents\n}\n\n"
        + "fn archive(owned order: Order) -> Int {\n    return order.total\n}\n\n"
        + "fn price(order: Order) -> Int {\n    return order.total\n}\n\n"
        + "async fn load(n: Int) -> Int {\n    return n\n}\n\n"
        + "async fn note(n: Int) {\n    print(\"{n}\")\n}\n\n"
        + "fn half(n: Int) -> Result<Int, Text> {\n    if n % 2 == 0 {\n        return Ok(n / 2)\n    }\n    return Err(\"odd\")\n}\n\n";

    private static string Run(params string[] lines) =>
        Prelude + "async fn run(limit: Int, xs: List<Int>) -> Int {\n" + string.Concat(lines.Select(line => "    " + line + "\n")) + "}\n";

    private static string Plain(params string[] lines) =>
        Prelude + "fn run(limit: Int) -> Int {\n" + string.Concat(lines.Select(line => "    " + line + "\n")) + "}\n";

    private static string ParallelCodes(CheckedFile file) =>
        string.Join(",", file.AllDiagnostics.Select(d => d.Code).Where(code => string.CompareOrdinal(code, "AGNI3420") >= 0 && string.CompareOrdinal(code, "AGNI3439") <= 0));

    private static string Applied(string text, SuggestedFix fix)
    {
        foreach (TextEdit edit in fix.Edits.OrderByDescending(e => e.Location.Span.Start))
        {
            text = text[..edit.Location.Span.Start] + edit.Replacement + text[edit.Location.Span.End..];
        }

        return text;
    }

    private static Task RowsAsync((string Label, string Source, Action<CheckedFile> Verify)[] rows, CancellationToken cancellationToken, ReferenceSet? references = null) =>
        RowsAsync([.. rows.Select(row => (row.Label, (Func<string>)(() => row.Source), row.Verify))], cancellationToken, references);

    private static async Task RowsAsync((string Label, Func<string> Source, Action<CheckedFile> Verify)[] rows, CancellationToken cancellationToken, ReferenceSet? references = null)
    {
        foreach (var row in rows)
        {
            await TestRows.RunAsync(
                row.Label,
                token =>
                {
                    token.ThrowIfCancellationRequested();
                    string source = row.Source();
                    row.Verify(references is null ? CheckText(source) : Checker.Check(Parser.Parse(new SourceFile("test.agni", source)), references));
                    return Task.CompletedTask;
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static Task Var_capture_is_refused(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("a var read in an item",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { load(total), load(1) }", "return a + b"),
                    static file =>
                    {
                        Diagnostic refused = Only(file, DiagnosticCodes.TaskReadsVar);
                        Check.Equal("total", Underlined(refused), "underlined");
                        Check.Contains("a task may only use frozen values or values handed over with 'owned'; write 'let snapshot = total' first", refused.Message);
                    }),
                ("a var read in two items is reported once",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { load(total), load(total + 1) }", "return a + b"),
                    static file => Check.Equal(DiagnosticCodes.TaskReadsVar.Code, Codes(file), "one diagnostic")),
                ("a var read inside an if block of an item",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { if limit > 0 { total } else { 0 }, load(1) }", "return a + b"),
                    static file => Check.Equal("total", Underlined(Only(file, DiagnosticCodes.TaskReadsVar)), "underlined")),
                ("a var read in the body of a parallel for",
                    Run("var bonus = limit", "bonus += 1", "let all = await parallel for x in xs { load(x + bonus) }", "return all.length"),
                    static file => Check.Equal("bonus", Underlined(Only(file, DiagnosticCodes.TaskReadsVar)), "underlined")),
            ],
            cancellationToken);

    [Test]
    private static async Task Shared_changeable_data_is_refused(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        await RowsAsync(
            [
                ("a mut argument",
                    Run("var order = Order(total: limit, note: \"\")", "order.total += 1", "let (a, _) = await parallel { load(1), add_line(mut order, 2) }", "return a"),
                    static file =>
                    {
                        Diagnostic refused = Only(file, DiagnosticCodes.TasksShareChangeable);
                        Check.Equal("order", Underlined(refused), "underlined");
                        Check.Contains("two tasks could change the same value at once; put it in a keeper", refused.Message.ToLowerInvariant());
                    }),
                ("a generic capture checks the concrete type", """
                    foreign "System.Text.StringBuilder" {
                        type Builder
                    }
                    fn count<T>(x: T) -> Int { return 1 }
                    async fn both<T>(x: T) {
                        let (_, _) = await parallel { count(x), count(x) }
                    }
                    async fn forward<U>(xs: List<U>) {
                        await both(xs)
                    }
                    async fn use_it(x: Builder) {
                        await forward([x])
                    }
                    """, static file =>
                    {
                        Diagnostic refused = Only(file, DiagnosticCodes.ForeignObjectInParallel);
                        Check.Equal("forward", Underlined(refused));
                        Check.Contains("both", refused.Message);
                        Check.Contains("Builder", refused.Message);
                    }),
                ("a generic inline function that keeps an opaque object", """
                    foreign "System.Text.StringBuilder" {
                        type Builder
                        fn new() -> Builder
                        fn Length(b: Builder) -> Int
                    }
                    fn size(b: Builder) -> Int { return Length(b) }
                    fn put<T>(mut xs: List<fn() -> Int>, x: T, f: fn(T) -> Int) {
                        mut xs.push(fn() -> Int { f(x) })
                    }
                    async fn go() -> Int {
                        var steps: List<fn() -> Int> = []
                        put(mut steps, new(), size)
                        let step = steps[0]
                        let (a, b) = await parallel { step(), step() }
                        return a + b
                    }
                    """, static file => Check.Contains("Using 'put' with 'Builder'", Only(file, DiagnosticCodes.ForeignObjectInClosure).Message)),
                ("a parallel loop over sequences", """
                    fn one() -> Seq<Int> { yield 1 }
                    async fn go() -> List<Int> {
                        let s = one()
                        return await parallel for x in [s, s] { x.to_list()[0] }
                    }
                    """, static file => Check.Contains("each would run its body again", Only(file, DiagnosticCodes.ForeignObjectInParallel).Message)),
                ("a sequence shared by two tasks", """
                    foreign "System.Text.StringBuilder" {
                        type Builder
                        fn new() -> Builder
                        fn Length(b: Builder) -> Int
                    }
                    fn size(b: Builder) -> Int { return Length(b) }
                    fn sizes(b: Builder) -> Seq<Int> { yield size(b) }
                    fn first(xs: Seq<Int>) -> Int { return xs.to_list()[0] }
                    async fn go() -> Int {
                        let xs = sizes(new())
                        let (a, _) = await parallel { first(xs), 1 }
                        return a
                    }
                    """, static file => Check.Equal("xs", Underlined(Only(file, DiagnosticCodes.ForeignObjectInParallel)))),
                ("opaque handle behind an interface capture", """
                    foreign "System.Text.StringBuilder" {
                        type Builder
                        fn new() -> Builder
                        fn Append(b: Builder, t: Text) -> Builder
                        fn Length(b: Builder) -> Int
                    }
                    interface Add {
                        fn add() -> Int
                    }
                    record R: Add {
                        b: Builder
                        fn add() -> Int {
                            let _ = Append(b, "x")
                            return Length(b)
                        }
                    }
                    async fn go(s: Add) -> Int {
                        let (a, b) = await parallel { s.add(), s.add() }
                        return a + b
                    }
                    async fn main() {
                        print("{await go(R(b: new()))}")
                    }
                    """,
                    static file => Check.Contains("Keep opaque .NET objects local", Only(file, DiagnosticCodes.ForeignObjectInParallel).Message)),
                ("opaque handle behind an interface loop item", """
                    foreign "System.Text.StringBuilder" {
                        type Builder
                        fn new() -> Builder
                        fn Append(b: Builder, t: Text) -> Builder
                        fn Length(b: Builder) -> Int
                    }
                    interface Add {
                        fn add() -> Int
                    }
                    record R: Add {
                        b: Builder
                        fn add() -> Int {
                            return Length(b)
                        }
                    }
                    fn one<T: Add>(x: T) -> Int {
                        return x.add()
                    }
                    async fn go<T>(xs: List<T>, f: fn(T) -> Int) -> List<Int> {
                        return await parallel for x in xs { f(x) }
                    }
                    async fn main() {
                        let r: Add = R(b: new())
                        let xs: List<Add> = [r, r]
                        let ys = await go(xs, fn(a: Add) -> Int { a.add() })
                        print("{ys}")
                    }
                    """,
                    static file => Check.Contains("Keep opaque .NET objects local", Only(file, DiagnosticCodes.ForeignObjectInParallel).Message)),
                ("parallel interface with a shareable provider", """
                    interface Add {
                        fn add() -> Int
                    }
                    record R: Add {
                        b: Int
                        fn add() -> Int {
                            return b
                        }
                    }
                    async fn go(s: Add) -> Int {
                        let (a, b) = await parallel { s.add(), s.add() }
                        return a + b
                    }
                    async fn main() {
                        print("{await go(R(b: 1))}")
                    }
                    """, Accepted),
                ("the record's own function in an inline function",
                    "record W {\n    id: Int\n\n    fn tax(n: Int) -> Int {\n        return n + id\n    }\n\n    fn all() -> Int {\n        let f = fn(x: Int) -> Int { tax(x) }\n        return f(1)\n    }\n}\n",
                    static file => Check.Contains("Calling the record's own function 'tax' inside an inline function", Only(file, DiagnosticCodes.NotYetSupported).Message)),
                ("a 'mut fn' of the record in an inline function",
                    "record W {\n    id: Int\n\n    mut fn add() {\n        id += 1\n    }\n\n    mut fn all() {\n        let f = fn() { mut add() }\n        f()\n    }\n}\n",
                    static file => Check.Contains("Call 'add' outside the inline function", Only(file, DiagnosticCodes.CannotChange).Message)),
                ("an owned parameter of the function around the block",
                    Prelude + "async fn keep(owned order: Order) -> Int {\n    let (a, b) = await parallel { price(order), load(1) }\n    return a + b\n}\n",
                    static file =>
                    {
                        Diagnostic refused = Only(file, DiagnosticCodes.TasksShareChangeable);
                        Check.Contains("'owned' parameter", refused.Message);
                    }),
                ("an owned parameter handed over in an item",
                    Prelude + "async fn keep(owned order: Order) -> Int {\n    let (a, b) = await parallel { archive(owned order), load(1) }\n    return a + b\n}\n",
                    static file => Check.Equal(DiagnosticCodes.TasksShareChangeable.Code, ParallelCodes(file), "refused")),
                ("an assignment to a var inside an item",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { if limit > 0 { total = 3 } else { total = 4 }, load(1) }", "return b"),
                    static file =>
                    {
                        Check.Equal(DiagnosticCodes.TasksShareChangeable.Code, ParallelCodes(file), "refused once");
                        Check.Equal("total", Underlined(file.AllDiagnostics.Single(d => d.Code == DiagnosticCodes.TasksShareChangeable.Code)), "underlined");
                    }),
            ],
            cancellationToken, references).ConfigureAwait(false);
    }

    [Test]
    private static Task Use_after_handing_to_a_task_is_refused(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("used after the block names the block's line",
                    Run("let order = Order(total: limit, note: \"\")", "let (a, b) = await parallel { archive(owned order), load(1) }", "return a + b + price(order)"),
                    static file =>
                    {
                        Diagnostic used = Only(file, DiagnosticCodes.UsedAfterHandedOver);
                        Check.Equal("order", Underlined(used), "underlined");
                        int blockLine = used.Location.Start.Line - 1;
                        Check.Contains($"handed over with 'owned' to a task of the 'parallel' block on line {blockLine}", used.Message);
                        Check.Equal("parallel", used.Location.File.Text.Substring(used.Related[0].Location.Span.Start, used.Related[0].Location.Span.Length), "related");
                    }),
                ("handed over in one item, read in another",
                    Run("let order = Order(total: limit, note: \"\")", "let (a, b) = await parallel { archive(owned order), price(order) }", "return a + b"),
                    static file =>
                    {
                        Diagnostic shared = Only(file, DiagnosticCodes.OwnedInTwoTasks);
                        Check.Equal("order", Underlined(shared), "the second item's use");
                    }),
                ("handed over in two items",
                    Run("let order = Order(total: limit, note: \"\")", "let (a, b) = await parallel { archive(owned order), archive(owned order) }", "return a + b"),
                    static file => Check.Equal(DiagnosticCodes.OwnedInTwoTasks.Code, Codes(file), "reported once")),
                ("a var handed over in one item is allowed, and a parallel for cannot hand one value to every item",
                    Run("var spare = Order(total: limit, note: \"\")", "spare.total += 1", "let order = Order(total: 1, note: \"\")", "let (a, b) = await parallel { archive(owned spare), load(1) }", "let all = await parallel for x in xs { archive(owned order) }", "return a + b + all.length"),
                    static file =>
                    {
                        Diagnostic used = Only(file, DiagnosticCodes.UsedAfterHandedOver);
                        Check.Equal("order", Underlined(used), "the parallel for body reached again");
                    }),
            ],
            cancellationToken);

    [Test]
    private static Task Await_and_question_mark_in_items(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("await in front of an item, or inside one",
                    Run("let (a, b) = await parallel { await load(1), load(2) + await load(3) }", "return a + b"),
                    static file =>
                    {
                        Check.Equal(string.Join(",", Enumerable.Repeat(DiagnosticCodes.WaitingInsideTask.Code, 3)), Codes(file), "the await in front, the await inside and the async call inside");
                        Check.Equal(1, file.AllDiagnostics.Count(d => d.Fixes.Count > 0), "only the whole item gets a fix");
                    }),
                ("an async call that is only part of an item, '?' and return",
                    Run("let (a, b) = await parallel { load(1) + 1, half(limit)? }", "let (c, d) = await parallel { if limit > 0 { return 1 } else { 2 }, load(1) }", "return a + b + c + d"),
                    static file =>
                    {
                        Check.Equal(string.Join(",", DiagnosticCodes.WaitingInsideTask.Code, DiagnosticCodes.LeavingInsideTask.Code, DiagnosticCodes.LeavingInsideTask.Code), ParallelCodes(file), "codes");
                        Check.Equal("?", Underlined(file.AllDiagnostics.First(d => d.Code == DiagnosticCodes.LeavingInsideTask.Code)), "the question mark");
                    }),
                ("a block with one item or none",
                    Run("await parallel { note(1) }", "await parallel { }", "return 0"),
                    static file =>
                    {
                        Check.Equal(DiagnosticCodes.ParallelNeedsTwoItems.Code + "," + DiagnosticCodes.ParallelNeedsTwoItems.Code, Codes(file), "both refused");
                        Check.Contains("Call it directly instead: 'note(1)'", file.AllDiagnostics.First().Message);
                    }),
            ],
            cancellationToken);

    [Test]
    private static Task Result_binding(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("each name gets its item's type",
                    Run("let order = Order(total: limit, note: \"\")", "let (a, _, c) = await parallel { price(order), load(1), half(4) }", "let d: Result<Int, Text> = c", "return a"),
                    static file =>
                    {
                        Accepted(file);
                        SyntaxNode statement = FirstOf(file, SyntaxKind.LetPattern);
                        SyntaxNode let = file.Tree.Root.DescendantNodesAndSelf().First(n => n.Kind == SyntaxKind.LetStatement && n.ChildNode(SyntaxKind.LetPattern) == statement);
                        IReadOnlyList<Symbol?> names = file.LetPatternSymbols[let];
                        Check.Equal("Int|_|Result<Int, Text>", string.Join("|", names.Select(n => n is null ? "_" : n.Type.ToString())), "types");
                    }),
                ("the number of names must match the items",
                    Run("let (a, b, c) = await parallel { load(1), load(2) }", "return 0"),
                    static file => Check.Contains("has 2 items", Only(file, DiagnosticCodes.LetPatternCountMismatch).Message)),
                ("a nothing-giving item is named with '_'",
                    Run("let (a, b) = await parallel { note(1), load(2) }", "let (_, c) = await parallel { note(1), load(2) }", "return c"),
                    static file => Check.Equal("a", Underlined(Only(file, DiagnosticCodes.NoValueToUse)), "named nothing")),
                ("values must be taken apart; nothing-giving blocks may stand alone",
                    Run("await parallel { note(1), note(2) }", "await parallel { load(1), note(2) }", "let x = await parallel { load(1), load(2) }", "return 0"),
                    static file =>
                    {
                        Check.Equal(DiagnosticCodes.UnusedResult.Code + "," + DiagnosticCodes.ParallelResultsNotTakenApart.Code, Codes(file), "codes");
                        Check.Equal("let (_, _) = ", file.AllDiagnostics.First().Fixes[0].Edits[0].Replacement, "ignore fix");
                    }),
                ("'let (...)' on anything else, and parallel for gives a list",
                    Run("let (a, b) = await load(1)", "let all = await parallel for x in xs { load(x) }", "let n: List<Int> = all", "let (c, d) = await parallel for x in xs { load(x) }", "return n.length"),
                    static file => Check.Equal(DiagnosticCodes.LetPatternOnlyForParallel.Code + "," + DiagnosticCodes.LetPatternOnlyForParallel.Code, Codes(file), "both refused")),
            ],
            cancellationToken);

    [Test]
    private static Task Parallel_needs_await(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("without await",
                    Run("let (a, b) = parallel { load(1), load(2) }", "return a + b"),
                    static file =>
                    {
                        Diagnostic missing = Only(file, DiagnosticCodes.ParallelWithoutAwait);
                        Check.Equal("parallel", Underlined(missing), "underlined");
                        Check.True(missing.Fixes[0].IsMachineSafe, "adding await is machine-safe");
                        Accepted(CheckText(ApplySafeFixes(file)));
                    }),
                ("in a function that is not async",
                    Plain("let (a, b) = await parallel { load(1), load(2) }", "return a + b"),
                    static file => Check.Equal("await", Underlined(Only(file, DiagnosticCodes.AwaitOutsideAsync)), "underlined")),
                ("a test may wait, and a parallel for needs await too",
                    Prelude + "test \"both\" {\n    let (a, b) = await parallel { load(1), load(2) }\n    assert a + b == 3\n}\n\nasync fn run(xs: List<Int>) -> Int {\n    let all = parallel for x in xs { load(x) }\n    return all.length\n}\n",
                    static file => Check.Equal(DiagnosticCodes.ParallelWithoutAwait.Code, Codes(file), "only the parallel for")),
            ],
            cancellationToken);

    [Test]
    private static Task Allowed_captures(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("let values, plain parameters and function values",
                    Run("let order = Order(total: limit, note: \"\")", "let twice = fn(n: Int) -> Int { n * 2 }", "let (a, b, c) = await parallel { price(order), twice(limit), load(xs.length) }", "return a + b + c"),
                    Accepted),
                ("loop values and the parallel for value",
                    Run("var sum = 0", "for x in xs {", "    let (a, b) = await parallel { load(x), load(limit) }", "    sum += a + b", "}", "let all = await parallel for y in xs { load(y * limit) }", "return sum + all.length"),
                    Accepted),
                ("frozen x of a var",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { load(frozen total), load(1) }", "return a + b"),
                    Accepted),
                ("a name declared inside the item and a loop inside the item",
                    Run("let (a, b) = await parallel { if limit > 0 { var n = 0", "    for x in xs {", "        n += x", "        if n > 9 {", "            break", "        }", "    }", "    n } else { 0 }, load(1) }", "return a + b"),
                    Accepted),
                ("nothing-giving items stand alone",
                    Run("await parallel { note(1), note(limit) }", "return 0"),
                    Accepted),
                ("keeper values are frozen handles",
                    "keeper Stock {\n    var on_hand: Int\n}\n\nfn look(stock: Stock) -> Int {\n    return 0\n}\n\n" + Prelude + "async fn run(stock: Stock) -> Int {\n    let (a, b) = await parallel { look(stock), load(1) }\n    return a + b\n}\n",
                    static file => Check.Equal(string.Empty, ParallelCodes(file), "no thread-rule codes: " + Codes(file))),
            ],
            cancellationToken);

    [Test]
    private static Task Fixes_are_offered(CancellationToken cancellationToken) =>
        RowsAsync(
            [
                ("copy the var into a let before the block",
                    Run("var total = limit", "total += 1", "let (a, b) = await parallel { load(total), load(total + 1) }", "return a + b"),
                    static file =>
                    {
                        SuggestedFix fix = Only(file, DiagnosticCodes.TaskReadsVar).Fixes.Single();
                        Check.True(!fix.IsMachineSafe, "a snapshot changes when the value is read, so it is not machine-safe");
                        string applied = Applied(file.Tree.File.Text, fix);
                        Check.Contains("    let snapshot = total\n    let (a, b) = await parallel { load(snapshot), load(snapshot + 1) }", applied);
                        Accepted(CheckText(applied));
                    }),
                ("remove await in front of a whole item",
                    Run("let (a, b) = await parallel { await load(1), load(2) }", "return a + b"),
                    static file => Accepted(CheckText(ApplySafeFixes(file)))),
                ("no fix where none is safe",
                    Run("let order = Order(total: limit, note: \"\")", "let (a, b) = await parallel { archive(owned order), price(order) }", "return a + b"),
                    static file => Check.Equal(0, Only(file, DiagnosticCodes.OwnedInTwoTasks).Fixes.Count, "no fix")),
            ],
            cancellationToken);
}
