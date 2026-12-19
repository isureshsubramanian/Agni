using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision282Tests
{
    private const string Small = "type Small = Int where value >= 1 and value <= 9\n\n";

    private const string Bump = "fn bump(mut x: Small) {\n    x = 2\n}\n\n";

    [Test]
    private static async Task A_written_number_that_keeps_the_rule_keeps_the_range_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n    print(\"{y}\")\n}\n");
        NoErrors(Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = (9)\n    y = s\n    bump(mut y)\n}\n");
    }

    [Test]
    private static async Task A_written_number_that_breaks_the_rule_is_refused_before_running(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        Diagnostic zero = OnlyError(Small + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 0\n    print(\"{y}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 0 does not fit Small", zero.Message);
        OnlyError(Small + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = -5\n    print(\"{y}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
    }

    [Test]
    private static async Task A_written_number_mixed_with_a_plain_value_still_gives_the_plain_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError(Small + Bump + "fn main() {\n    let s: Small = 3\n    let n = 5\n    var y = s\n    y = 4\n    y = n\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
        OnlyError(Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4 + 1\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
    }

    [Test]
    private static Task A_var_kept_by_a_written_number_runs_the_same(CancellationToken cancellationToken) =>
        RunsAsync(
            "d282written",
            Small + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    print(\"{y}\")\n    bump(mut y)\n    print(\"{y}\")\n}\n",
            "4\n2\n",
            cancellationToken);
}
