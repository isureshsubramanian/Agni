using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.TestRunner;
using Agni.Tests.Tested;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class Review7FoundTests
{
    [Test(FullGate = true)]
    private static async Task Written_patterns_match_range_values(CancellationToken cancellationToken)
    {
        (string Label, string Name, string Source, string Output)[] cases =
        [
            ("number", "r7match",
                Quantity + "fn name(q: Quantity) -> Text {\n    return match q {\n        5 => \"five\"\n        _ => \"other\"\n    }\n}\n\n"
                + "fn main() {\n    let q: Quantity = 5\n    let o: Quantity? = Some(7)\n    print(name(q))\n    match o {\n        Some(7) => print(\"seven\")\n        _ => print(\"other\")\n    }\n}\n",
                "five\nseven\n"),
            ("text", "r7matchtext",
                "type Code = Text where value != \"\"\n\nfn main() {\n    let c: Code = \"a\"\n    match c {\n        \"a\" => print(\"A\")\n        _ => print(\"other\")\n    }\n}\n",
                "A\n"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Label, token => RunsAsync(row.Name, row.Source, row.Output, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(FullGate = true)]
    private static async Task A_refused_written_value_is_shown_the_way_it_is_written(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic brace = OnlyError("type Code = Text where value != \"\\{\"\n\nfn main() {\n    let c: Code = \"\\{\"\n    print(c)\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value \"\\{\" does not fit Code", brace.Message);
        Diagnostic million = OnlyError("type Big = Float where value != 1000000.0\n\nfn main() {\n    let b: Big = 1.0e6\n    print(\"{b}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value 1000000.0 does not fit Big", million.Message);
        Diagnostic zero = OnlyError("type Nonzero = Float where value != 0.0\n\nfn main() {\n    let z: Nonzero = -0.0\n    print(\"{z}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Contains("The value -0.0 does not fit Nonzero", zero.Message);
    }

    internal static async Task Generated_tests_give_a_range_parameter_only_values_that_keep_its_rule(CancellationToken cancellationToken)
    {
        const string source = "type Small = Int where value >= 1 and value <= 9\n\nfn twice(q: Small) -> Int\n    ensures result >= 2\n{\n    return q * 2\n}\n\n"
            + "record Line {\n    q: Small\n}\n\nfn cost(l: Line) -> Int\n    ensures result > 0\n{\n    return l.q\n}\n";
        GeneratedReport report = await GeneratedKit.RunAsync(source, cancellationToken).ConfigureAwait(false);
        GeneratedKit.Survives(report, "twice");
        GeneratedKit.Survives(report, "cost");
    }
}
