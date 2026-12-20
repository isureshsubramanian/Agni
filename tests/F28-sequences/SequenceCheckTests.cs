using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Sequences;

internal static class SequenceCheckTests
{
    private const string One = "fn one() -> Seq<Int> { yield 1 }\n";

    internal static string SamplePath(string name) =>
        Path.Combine(Repo.Root, "tests", "F28-sequences", "Samples", name + ".agni");

    [Test(Smoke = true)]
    private static Task Sequence_refusals(CancellationToken cancellationToken)
    {
        (string Name, DiagnosticCodeInfo Code, string Span)[] rows =
        [
            ("reject-top-level", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-ordinary", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-main", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-test", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-inline", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-lemma", DiagnosticCodes.YieldOutsideSequence, "yield"),
            ("reject-no-yield", DiagnosticCodes.SequenceMissingYield, "Seq<Int>"),
            ("reject-return-value-before-yield", DiagnosticCodes.SequenceReturnValue, "5"),
            ("reject-return-value", DiagnosticCodes.SequenceReturnValue, "5"),
            ("reject-wrong-item", DiagnosticCodes.SequenceYieldType, "\"no\""),
            ("reject-nothing-item", DiagnosticCodes.SequenceYieldType, "noop()"),
            ("reject-async", DiagnosticCodes.SequenceWaiting, "async"),
            ("reject-ordinary-async", DiagnosticCodes.SequenceWaiting, "yield"),
            ("reject-await", DiagnosticCodes.SequenceWaiting, "await"),
            ("reject-mut-parameter", DiagnosticCodes.SequenceParameter, "mut"),
            ("reject-owned-parameter", DiagnosticCodes.SequenceParameter, "owned"),
            ("reject-ensures", DiagnosticCodes.SequenceEnsures, "ensures"),
            ("reject-equality", DiagnosticCodes.SequenceComparison, "=="),
            ("reject-inequality", DiagnosticCodes.SequenceComparison, "!="),
            ("reject-nested-equality", DiagnosticCodes.SequenceComparison, "=="),
            ("reject-printing", DiagnosticCodes.SequencePrinting, "s"),
            ("reject-interpolation", DiagnosticCodes.SequencePrinting, "s"),
            ("reject-nested-interpolation", DiagnosticCodes.SequencePrinting, "s"),
            ("reject-forall", DiagnosticCodes.SequenceQuantifier, "s"),
            ("reject-exists", DiagnosticCodes.SequenceQuantifier, "s"),
            ("reject-decreases", DiagnosticCodes.SequenceLoopDecreases, "decreases"),
            ("reject-loop-assignment", DiagnosticCodes.SequenceLoopChange, "s"),
            ("reject-nested-loop-assignment", DiagnosticCodes.SequenceLoopChange, "s"),
            ("reject-mut-argument", DiagnosticCodes.SequenceLoopChange, "s"),
            ("reject-bare-seq", DiagnosticCodes.SequenceTypeArguments, ""),
            ("reject-two-item-types", DiagnosticCodes.SequenceTypeArguments, "<Int, Text>"),
            ("reject-invalid-item-type", DiagnosticCodes.SequenceTypeArguments, "Nothing"),
            ("reject-to_list-arity", DiagnosticCodes.SequenceMethod, "(1)"),
            ("reject-unknown-sequence-method", DiagnosticCodes.SequenceMethod, "count"),
        ];
        return CaseRows.RunAsync([.. rows.Select(row => (row.Name, (Func<CancellationToken, Task>)(async token =>
        {
            string path = SamplePath(row.Name);
            string source = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
            CheckedFile file = Checker.Check(Parser.Parse(new SourceFile(path, source)));
            Diagnostic error = Only(file, row.Code);
            Check.Equal(row.Span, Underlined(error), "underline");
            Check.True(error.Fixes.Count > 0 && error.Fixes.All(fix => !fix.IsMachineSafe), "a fix is offered for review");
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
