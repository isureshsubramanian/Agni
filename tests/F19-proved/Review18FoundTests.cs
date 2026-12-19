using Agni.Obligations;
using Agni.Tests.Bounded;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class Review18FoundTests
{
    private const string NonZero =
        "fn nonzero(v: Int) -> Bool {\n    if v != 0 {\n        return true\n    }\n    return false\n}\n\n"
        + "type Nz = Int where nonzero(value)\n\n";

    private const string InRecord =
        "record Box {\n    q: Nz\n    w: Int\n}\n\n"
        + "fn inv(b: Box) -> Int {\n    return 100 / b.q\n}\n\n"
        + "fn main() {\n    print(\"{inv(Box(q: 3, w: 1))}\")\n}\n";

    private const string InChoice =
        "choice Pick {\n    One(q: Nz)\n    Two(w: Int)\n}\n\n"
        + "fn inv(p: Pick) -> Int {\n    match p {\n        One(q) => return 100 / q\n        Two(w) => return 0\n    }\n}\n\n"
        + "fn main() {\n    print(\"{inv(One(q: 2))}\")\n}\n";

    private const string InOption =
        "fn inv(o: Nz?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn main() {\n    print(\"{inv(Some(4))}\")\n}\n";

    private const string InNestedRecord =
        "record Inner {\n    q: Nz\n}\n\n"
        + "record Outer {\n    inner: Inner\n    w: Int\n}\n\n"
        + "fn inv(o: Outer) -> Int {\n    return 100 / o.inner.q\n}\n\n"
        + "fn main() {\n    print(\"{inv(Outer(inner: Inner(q: 5), w: 1))}\")\n}\n";

    private const string InListOfRecords =
        "record Box {\n    q: Nz\n    w: Int\n}\n\n"
        + "fn inv(xs: List<Box>) -> Int {\n    if xs.length > 0 {\n        return 100 / xs[0].q\n    }\n    return 0\n}\n\n"
        + "fn main() {\n    print(\"{inv([Box(q: 3, w: 1)])}\")\n}\n";

    private const string BothOptions =
        "type Pos = Int where value > 0\n\n"
        + "fn plain(o: Int?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn inv(o: Pos?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn main() {\n    print(\"{inv(Some(4))}\")\n}\n";

    private static async Task NotBrokenAsync(string source, CancellationToken cancellationToken)
    {
        VerificationReport report = await BoundedKit.PlainAsync(source, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<OverflowVerdict> divide = ProvedKit.Overflows(report, "inv");
        Check.Equal(1, divide.Count, "one division in inv");
        Check.True(
            !divide[0].IsBroken,
            "100 / q is not Broken: the only breaking input has q = 0, which the rule of Nz refuses, so no caller can pass it; it was reported with "
            + (divide[0].Counterexample?.Shown ?? string.Empty));
        Check.True(!divide[0].Proved, "100 / q stays not sure: the prover cannot follow nonzero");
    }

    [Test(FullGate = true)]
    private static Task A_record_field_value_that_breaks_its_range_rule_is_not_reported_broken(CancellationToken cancellationToken) =>
        NotBrokenAsync(NonZero + InRecord, cancellationToken);

    [Test(FullGate = true)]
    private static Task A_choice_case_field_value_that_breaks_its_range_rule_is_not_reported_broken(CancellationToken cancellationToken) =>
        NotBrokenAsync(NonZero + InChoice, cancellationToken);

    [Test(FullGate = true)]
    private static Task An_optional_value_that_breaks_its_range_rule_is_not_reported_broken(CancellationToken cancellationToken) =>
        NotBrokenAsync(NonZero + InOption, cancellationToken);

    [Test(FullGate = true)]
    private static Task A_nested_record_field_value_that_breaks_its_range_rule_is_not_reported_broken(CancellationToken cancellationToken) =>
        NotBrokenAsync(NonZero + InNestedRecord, cancellationToken);

    [Test(FullGate = true)]
    private static Task A_list_of_records_whose_field_needs_a_rule_is_not_reported_broken(CancellationToken cancellationToken) =>
        NotBrokenAsync(NonZero + InListOfRecords, cancellationToken);

    [Test(FullGate = true)]
    private static async Task The_note_names_the_field_that_breaks_the_rule(CancellationToken cancellationToken)
    {
        VerificationReport report = await BoundedKit.PlainAsync(NonZero + InNestedRecord, cancellationToken).ConfigureAwait(false);
        OverflowVerdict divide = ProvedKit.Overflows(report, "inv").Single();
        Check.Contains(
            "the candidate input o = Outer(inner: Inner(q: 0), w: 0) breaks the rule of Nz (nonzero(value)) in field q of field inner of o, so no caller can pass it",
            divide.Reason);
    }

    [Test(FullGate = true)]
    private static async Task An_optional_range_value_and_an_optional_plain_value_in_one_file_keep_apart(CancellationToken cancellationToken)
    {
        VerificationReport report = await BoundedKit.PlainAsync(BothOptions, cancellationToken).ConfigureAwait(false);
        OverflowVerdict plain = ProvedKit.Overflows(report, "plain").Single();
        Check.True(!plain.Proved, "100 / q for an Int? is never proved: Some(0) is a value of Int?");
        Check.True(plain.IsBroken, "Some(0) breaks plain: " + plain.Reason);
        OverflowVerdict ranged = ProvedKit.Overflows(report, "inv").Single();
        Check.True(!ranged.IsBroken, "Some(0) is not a value of Pos?, so inv is not Broken: " + ranged.Reason);
        Check.True(ranged.Proved, "Pos? has its own internal type (D-316), so the rule of Pos is a fact inside Some: " + ranged.Reason);
    }

    [Test(FullGate = true)]
    private static async Task Verify_compiled_does_not_report_a_record_field_that_breaks_its_rule(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("r18-compiled");
        await kit.WriteAsync("box.agni", NonZero + InRecord, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "box.agni", "--compiled").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "nothing is Broken. " + result.Output + result.Error);
        Check.Contains("breaks the rule of Nz (nonzero(value)) in field q of b, so no caller can pass it", result.Output);
    }
}
