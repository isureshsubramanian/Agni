using Agni.Diagnostics;
using Agni.TestRunner;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class OwnerDecision290Tests
{
    private const string Helper = "fn small(n: Int) -> Bool {\n    if n > 9 {\n        return false\n    }\n    return n >= 1\n}\n\ntype Small = Int where small(value)\n\n";

    private const string Bump = "fn bump(mut x: Small) {\n    x = 2\n}\n\n";

    private const string Name = "type Name = Text where value != \"\"\n\nfn rename(mut n: Name) {\n    n = \"bo\"\n}\n\n";

    [Test]
    private static async Task A_written_number_makes_the_var_plain_when_the_rule_cannot_be_decided_before_running(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        OnlyError(Helper + Bump + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 4\n    bump(mut y)\n}\n", DiagnosticCodes.TypeMismatch);
        NoErrors(Helper + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 40\n    print(\"{y}\")\n}\n");
    }

    [Test]
    private static async Task A_var_without_a_written_number_keeps_an_undecided_range_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Helper + Bump + "fn main() {\n    let s: Small = 3\n    let t: Small = 5\n    var y = s\n    y = t\n    bump(mut y)\n}\n");
    }

    [Test]
    private static Task A_var_made_plain_by_a_written_number_runs_without_a_rule_stop(CancellationToken cancellationToken) =>
        RunsAsync(
            "d290plain",
            Helper + "fn main() {\n    let s: Small = 3\n    var y = s\n    y = 40\n    print(\"{y}\")\n}\n",
            "40\n",
            cancellationToken);

    [Test]
    private static async Task Written_text_that_keeps_the_rule_keeps_a_range_type_over_text(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        NoErrors(Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"eve\"\n    rename(mut n)\n    print(n)\n}\n");
        Diagnostic empty = OnlyError(Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"\"\n    print(n)\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("does not fit Name", empty.Message);
    }

    [Test]
    private static async Task Written_text_makes_the_var_plain_when_the_rule_cannot_be_decided(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        const string Word = "fn filled(t: Text) -> Bool {\n    if t == \"\" {\n        return false\n    }\n    return true\n}\n\ntype Word = Text where filled(value)\n\nfn redo(mut w: Word) {\n    w = \"x\"\n}\n\n";
        OnlyError(Word + "fn main() {\n    let a: Word = \"ana\"\n    var w = a\n    w = \"eve\"\n    redo(mut w)\n}\n", DiagnosticCodes.TypeMismatch);
        NoErrors(Word + "fn main() {\n    let a: Word = \"ana\"\n    var w = a\n    w = \"\"\n    print(w)\n}\n");
    }

    [Test]
    private static Task A_var_kept_by_written_text_runs_the_same(CancellationToken cancellationToken) =>
        RunsAsync(
            "d290text",
            Name + "fn main() {\n    let a: Name = \"ana\"\n    var n = a\n    n = \"eve\"\n    print(n)\n    rename(mut n)\n    print(n)\n}\n",
            "eve\nbo\n",
            cancellationToken);
}
