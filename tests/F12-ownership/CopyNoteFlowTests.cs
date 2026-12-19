using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class CopyNoteFlowTests
{
    [Test]
    private static async Task Copy_notes_follow_branches_loops_and_new_aliases(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string[] Writes)[] rows =
        [
            ("new alias after both branches detach",
                """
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
                """,
                ["mut updated.push(1)", "mut updated.push(3)", "mut updated.push(5)"]),
            ("loop entry, back edge and exit",
                """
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
                """,
                ["mut updated.push(i)", "mut updated.push(3)"]),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                ExpectCopies(row.Source, row.Writes);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    private static void ExpectCopies(string source, string[] expected)
    {
        CheckedFile file = CheckText(source);
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        string[] writes = [.. file.Diagnostics.Where(static d => d.Code == DiagnosticCodes.CollectionCopied.Code)
            .Select(d => source.ReplaceLineEndings("\n").Split('\n')[d.Location.Start.Line - 1].Trim())];
        Check.Equal(string.Join("\n", expected), string.Join("\n", writes), "the writes with copy notes");
    }
}
