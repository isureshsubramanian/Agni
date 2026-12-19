using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class CopyNoteFlowTests
{
    [Test]
    private static async Task Both_branches_detach_and_a_new_alias_can_copy_again(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string source = """
            fn update(items: List<Int>, choose: Bool) -> List<Int> {
                var updated = items
                if choose {
                    mut updated.push(1)
                    mut updated.push(2)
                } else {
                    mut updated.push(3)
                }
                mut updated.push(4)
                let saved = updated
                mut updated.push(5)
                mut updated.push(6)
                return updated
            }
            """;

        ExpectCopies(source, "mut updated.push(1)", "mut updated.push(3)", "mut updated.push(5)");
    }

    [Test]
    private static async Task A_loop_can_be_skipped_and_a_back_edge_can_share_again(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string source = """
            fn update(items: List<Int>, count: Int) -> List<Int> {
                var updated = items
                for i in 0..count {
                    mut updated.push(i)
                    mut updated.push(2)
                    let saved = updated
                }
                mut updated.push(3)
                mut updated.push(4)
                return updated
            }
            """;

        ExpectCopies(source, "mut updated.push(i)", "mut updated.push(3)");
    }

    private static void ExpectCopies(string source, params string[] expected)
    {
        CheckedFile file = CheckText(source);
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        string[] writes = [.. file.Diagnostics.Where(static d => d.Code == DiagnosticCodes.CollectionCopied.Code)
            .Select(d => source.ReplaceLineEndings("\n").Split('\n')[d.Location.Start.Line - 1].Trim())];
        Check.Equal(string.Join("\n", expected), string.Join("\n", writes), "the writes with copy notes");
    }
}
