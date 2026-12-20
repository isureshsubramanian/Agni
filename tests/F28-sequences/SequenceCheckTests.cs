using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Sequences;

internal static class SequenceCheckTests
{
    private const string One = "fn one() -> Seq<Int> { yield 1 }\n";

    [Test(Smoke = true)]
    private static Task Sequence_refusals(CancellationToken cancellationToken)
    {
        (string Label, string Source, DiagnosticCodeInfo Code, string Span)[] rows =
        [
            ("top level", "yield 1", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("ordinary", "fn bad() -> Int { yield 1 }", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("main", "fn main() { yield unknown }", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("test", "test \"bad\" { yield 1 }", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("inline", "fn main() { let f = fn() -> Seq<Int> { yield 1 } }", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("lemma", "lemma bad() { yield 1 }", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("no yield", "fn bad() -> Seq<Int> { return }", DiagnosticCodes.SequenceMissingYield, "Seq<Int>"),
            ("return value before yield", "fn bad() -> Seq<Int> {\n    return 5\n    yield 1\n}", DiagnosticCodes.SequenceReturnValue, "5"),
            ("return value", "fn bad() -> Seq<Int> {\n    yield 1\n    return 5\n}", DiagnosticCodes.SequenceReturnValue, "5"),
            ("wrong item", "fn bad() -> Seq<Int> { yield \"no\" }", DiagnosticCodes.SequenceYieldType, "\"no\""),
            ("nothing item", "fn noop() {}\nfn bad() -> Seq<Int> { yield noop() }", DiagnosticCodes.SequenceYieldType, "noop()"),
            ("async", "async fn bad() -> Seq<Int> { yield await missing() }", DiagnosticCodes.SequenceWaiting, "async"),
            ("ordinary async", "async fn bad() -> Int { yield 1 }", DiagnosticCodes.SequenceWaiting, "yield"),
            ("await", "async fn load() -> Int { return 1 }\nfn bad() -> Seq<Int> { yield await load() }", DiagnosticCodes.SequenceWaiting, "await"),
            ("mut parameter", "fn bad(mut n: Int) -> Seq<Int> { yield n }", DiagnosticCodes.SequenceParameter, "mut"),
            ("owned parameter", "fn bad(owned n: Int) -> Seq<Int> { yield n }", DiagnosticCodes.SequenceParameter, "owned"),
            ("ensures", "fn bad() -> Seq<Int>\n    ensures result == result\n{ yield 1 }", DiagnosticCodes.SequenceEnsures, "ensures"),
            ("equality", "fn bad(s: Seq<Int>, t: Seq<Int>) -> Bool { return s == t }", DiagnosticCodes.SequenceComparison, "=="),
            ("inequality", "fn bad(s: Seq<Int>, t: Seq<Text>) -> Bool { return s != t }", DiagnosticCodes.SequenceComparison, "!="),
            ("nested equality", "fn bad(s: List<Seq<Int>>) -> Bool { return s == s }", DiagnosticCodes.SequenceComparison, "=="),
            ("printing", "fn bad(s: Seq<Int>) { print(s) }", DiagnosticCodes.SequencePrinting, "s"),
            ("interpolation", "fn bad(s: Seq<Int>) { print(\"{s}\") }", DiagnosticCodes.SequencePrinting, "s"),
            ("nested interpolation", "fn bad(s: List<Seq<Int>>) { print(\"{s}\") }", DiagnosticCodes.SequencePrinting, "s"),
            ("forall", "fn bad(s: Seq<Int>)\n    requires forall x in s: x + true\n{}", DiagnosticCodes.SequenceQuantifier, "s"),
            ("exists", "fn bad(s: Seq<Int>) -> Bool { return exists x in s: x == 1 }", DiagnosticCodes.SequenceQuantifier, "s"),
            ("decreases", "fn bad(s: Seq<Int>) {\n    for x in s\n        decreases missing\n    {}\n}", DiagnosticCodes.SequenceLoopDecreases, "decreases"),
            ("loop assignment", One + "fn main() {\n    var s = one()\n    for x in (s) { s = one() }\n}", DiagnosticCodes.SequenceLoopChange, "s"),
            ("nested loop assignment", One + "fn main() {\n    var s = one()\n    for x in s {\n        for y in s {}\n        s = one()\n    }\n}", DiagnosticCodes.SequenceLoopChange, "s"),
            ("mut argument", One + "fn reset(mut s: Seq<Int>) { s = one() }\nfn main() {\n    var s = one()\n    for x in s { reset(mut s) }\n}", DiagnosticCodes.SequenceLoopChange, "s"),
            ("bare Seq", "fn bad(s: Seq) {}", DiagnosticCodes.SequenceTypeArguments, ""),
            ("two item types", "fn bad(s: Seq<Int, Text>) {}", DiagnosticCodes.SequenceTypeArguments, "<Int, Text>"),
            ("invalid item type", "fn bad(s: Seq<Nothing>) {}", DiagnosticCodes.SequenceTypeArguments, "Nothing"),
            ("to_list arity", One + "fn bad() -> List<Int> { return one().to_list(1) }", DiagnosticCodes.SequenceMethod, "(1)"),
            ("unknown sequence method", One + "fn bad() -> Int { return one().count() }", DiagnosticCodes.SequenceMethod, "count"),
        ];
        return CaseRows.RunAsync([.. rows.Select(row => (row.Label, (Func<CancellationToken, Task>)(_ =>
        {
            Diagnostic error = RejectedWith(row.Source, row.Code);
            Check.Equal(row.Span, Underlined(error), "underline");
            Check.True(error.Fixes.Count > 0 && error.Fixes.All(fix => !fix.IsMachineSafe), "a fix is offered for review");
            return Task.CompletedTask;
        })))], cancellationToken);
    }

    [Test(Smoke = true)]
    private static Task Sequence_shapes(CancellationToken cancellationToken)
    {
        (string Label, string Source)[] rows =
        [
            ("evens", """
                fn evens(limit: Int) -> Seq<Int>
                    requires limit >= 0
                {
                    for i in 0..limit {
                        if i % 2 == 0 { yield i }
                    }
                }
                """),
            ("naturals", """
                fn naturals() -> Seq<Int> {
                    var n = 0
                    while true {
                        print("making {n}")
                        yield n
                        n += 1
                    }
                }
                """),
            ("pairs", One + """
                fn pairs() -> Seq<Int> {
                    for a in one() {
                        for b in one() { yield a * 100 + b }
                    }
                }
                """),
            ("parameter and list result", "fn collect(s: Seq<Text>) -> List<Text> { return s.to_list() }"),
            ("let and bare return", One + """
                fn stop() -> Seq<Int> {
                    let s: Seq<Int> = one()
                    for x in s {
                        yield x
                        return
                    }
                }
                """),
            ("field and list item", One + """
                record Holder { source: Seq<Int> }
                fn collect() -> List<Int> {
                    let h = Holder(source: one())
                    let items: List<Seq<Int>> = [h.source, one()]
                    return items[0].to_list()
                }
                """),
            ("invariant, break and continue", One + """
                fn main() {
                    var sum = 0
                    for item in one()
                        invariant sum >= 0
                    {
                        if item == 0 { continue }
                        sum += item
                        if sum > 20 { break }
                    }
                    print("{sum}")
                }
                """),
            ("changes outside loop and to another variable", One + """
                fn main() {
                    var s = one()
                    var other = one()
                    for x in s { other = one() }
                    s = other
                }
                """),
            ("generic item inference", One + """
                fn collect<T>(s: Seq<T>) -> List<T> { return s.to_list() }
                fn main() {
                    let xs: List<Int> = collect(one())
                    print("{xs}")
                }
                """),
            ("nested sequence items", One + """
                fn nested() -> Seq<Seq<Int>> { yield one() }
                fn main() {
                    let xs: List<Seq<Int>> = nested().to_list()
                }
                """),
        ];
        return CaseRows.RunAsync([.. rows.Select(row => (row.Label, (Func<CancellationToken, Task>)(_ =>
        {
            CheckedFile file = CheckText(row.Source);
            Accepted(file);
            foreach (SyntaxNode yield in file.Tree.Root.DescendantNodesAndSelf().Where(node => node.Kind == SyntaxKind.YieldStatement))
            {
                Check.True(yield.ChildNodes().Any(), "yield has a parsed value");
            }

            return Task.CompletedTask;
        })))], cancellationToken);
    }
}
