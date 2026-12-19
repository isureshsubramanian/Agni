using Agni.TestRunner;
using static Agni.Tests.Editing.EditKit;

namespace Agni.Tests.Editing;

internal static class EditMultiLineTests
{
    private const string Head = "fn f(flag: Bool)\n    requires true\n";
    private const string Clause = "ensures match flag {\ntrue => true\nfalse => true\n}";
    private const string Expected = Head + "    ensures match flag {\n        true => true\n        false => true\n    }\n{}\n";

    [Test]
    private static async Task Add_line_accepts_one_multiline_promise(CancellationToken cancellationToken)
    {
        Edited(await EditTextAsync("add-multiline", Head + "{}\n", cancellationToken,
            "add-line", "--fn", "f", "--text", Clause).ConfigureAwait(false), Expected);
    }

    [Test]
    private static async Task Replace_line_accepts_one_multiline_promise(CancellationToken cancellationToken)
    {
        Edited(await EditTextAsync("replace-multiline", Head + "    ensures true\n{}\n", cancellationToken,
            "replace-line", "--fn", "f", "--line", "2", "--text", Clause).ConfigureAwait(false), Expected);
    }
}
