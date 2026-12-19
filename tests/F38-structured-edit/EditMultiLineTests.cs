using Agni.TestRunner;
using static Agni.Tests.Editing.EditKit;

namespace Agni.Tests.Editing;

internal static class EditMultiLineTests
{
    private const string Head = "fn f(flag: Bool)\n    requires true\n";
    private const string Clause = "ensures match flag {\ntrue => true\nfalse => true\n}";
    private const string Expected = Head + "    ensures match flag {\n        true => true\n        false => true\n    }\n{}\n";

    [Test]
    private static async Task Edits_accept_a_multiline_promise(CancellationToken cancellationToken)
    {
        (string Label, string FileLabel, string Source, string[] Arguments)[] rows =
        [
            ("add", "add-multiline", Head + "{}\n", ["add-line", "--fn", "f", "--text", Clause]),
            ("replace", "replace-multiline", Head + "    ensures true\n{}\n", ["replace-line", "--fn", "f", "--line", "2", "--text", Clause]),
        ];
        foreach (var (label, fileLabel, source, arguments) in rows)
        {
            try
            {
                Edited(await EditTextAsync(fileLabel, source, cancellationToken, arguments).ConfigureAwait(false), Expected);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }
}
