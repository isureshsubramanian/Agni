using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class FormatterBreakTests
{
    [Test]
    private static async Task Formatter_preserves_continuation_breaks(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, (string Expected, string Input)[] Cases)[] rows =
        [
            ("operator break in parentheses",
            [
                ("fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n",
                    "fn main() {\n    let total = (first +\n        second)\n    show(total *\n        3)\n}\n"),
            ]),
            ("dot break in parentheses",
            [
                ("fn main() {\n    let b = (a\n        .to_float())\n}\n",
                    "fn main() {\n    let b = (a\n        .to_float())\n}\n"),
            ]),
            ("operator and dot breaks",
            [
                ("fn f() {\n    let a = first +\n        second\n    let b = items\n        .filter(keep)\n        .count()\n}\n",
                    "fn f() {\nlet a = first +\nsecond\nlet b = items\n.filter(keep)\n          .count()\n}\n"),
            ]),
        ];
        FormatterKit.CheckLayouts(rows, cancellationToken);
    }
}
