using Agni.Obligations;
using Agni.Tests.Bounded;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static class OwnerDecision316Tests
{
    private const string Pos = "type Pos = Int where value > 0\n\n";

    private const string Options =
        Pos
        + "fn plain(o: Int?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn inv(o: Pos?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn main() {\n    print(\"{inv(Some(4))} {plain(Some(5))}\")\n}\n";

    private const string Results =
        Pos
        + "fn plain(r: Result<Int, Text>) -> Int {\n    match r {\n        Ok(q) => return 100 / q\n        Err(why) => return 0\n    }\n}\n\n"
        + "fn inv(r: Result<Pos, Text>) -> Int {\n    match r {\n        Ok(q) => return 100 / q\n        Err(why) => return 0\n    }\n}\n\n"
        + "fn main() {\n    print(\"{inv(Ok(4))} {plain(Ok(5))}\")\n}\n";

    private const string PlainFirst =
        Pos
        + "fn plain(o: Int?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn inv(xs: List<Pos?>) -> Int {\n    if xs.length > 0 {\n        match xs[0] {\n            Some(q) => return 100 / q\n            None => return 0\n        }\n    }\n    return 0\n}\n\n"
        + "fn main() {\n    print(\"{inv([Some(4)])} {plain(Some(5))}\")\n}\n";

    private static async Task ApartAsync(string source, string inside, CancellationToken cancellationToken)
    {
        VerificationReport report = await BoundedKit.PlainAsync(source, cancellationToken).ConfigureAwait(false);
        OverflowVerdict plain = ProvedKit.Overflows(report, "plain").Single();
        Check.True(!plain.Proved, "100 / q over the plain type is never proved: " + plain.Reason);
        Check.True(plain.IsBroken, inside + " breaks plain: " + plain.Reason);
        Check.Contains(inside, plain.Counterexample?.Shown ?? string.Empty);
        OverflowVerdict ranged = ProvedKit.Overflows(report, "inv").Single(static o => o.Operation.Operation == Agni.Core.CoreOperation.DivideInt);
        Check.True(ranged.Proved, "the range type keeps its own internal type, so its rule is a fact: " + ranged.Reason);
        Check.True(ProvedKit.Overflows(report, "inv").All(static o => o.Proved), "a list index under 'xs.length > 0' is proved inside the list");
        ProvedKit.EveryProofPassesTheKernel(report);
    }

    [Test]
    private static async Task Range_types_keep_their_rules_alongside_plain_types(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Counterexample)[] cases =
        [
            ("optional", Options, "Some(0)"),
            ("result", Results, "Ok(0)"),
            ("list of optionals", PlainFirst, "Some(0)"),
        ];
        foreach (var row in cases)
        {
            try
            {
                await ApartAsync(row.Source, row.Counterexample, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{row.Label}: {failure.Message}", failure);
            }
        }
    }
}
