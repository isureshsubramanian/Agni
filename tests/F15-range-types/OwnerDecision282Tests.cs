using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision282Tests
{
    private const string Small = "type Small = Int where value >= 1 and value <= 9\n\n";

    private const string Bump = "fn bump(mut x: Small) {\n    x = 2\n}\n\n";

    [Test]
    private static async Task Written_numbers_can_keep_widen_or_break_the_inferred_range(CancellationToken cancellationToken)
    {
        DiagnosticCase[] cases =
        [
            new("fitting number",
                Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n    print(\"{y}\")\n}\n"),
            new("parenthesized upper bound",
                Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = (9)\n    y = s\n    bump(mut y)\n}\n"),
            new("zero",
                Small + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 0\n    print(\"{y}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "The value 0 does not fit Small"),
            new("negative number",
                Small + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = -5\n    print(\"{y}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule),
            new("later plain assignment",
                Small + Bump + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var y = s\n    y = 4\n    y = n\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch),
            new("arithmetic assignment",
                Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4 + 1\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }
}
