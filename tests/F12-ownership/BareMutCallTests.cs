using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class BareMutCallTests
{
    private const string Counter =
        "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    mut fn twice() {\n        bump()\n    }\n}\n";

    internal const string MarkedCounter =
        "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    mut fn add(n: Int) {\n        count += n\n    }\n\n"
        + "    mut fn twice() {\n        mut bump()\n        mut bump()\n    }\n\n    mut fn many(n: Int) {\n        mut add(n)\n        mut twice()\n    }\n}\n\n";

    [Test(Smoke = true)]
    private static Task Bare_mut_calls_check_markers_and_receivers(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("invalid calls", Bare_mut_calls_require_the_marker_and_a_mut_receiver_function),
                ("accepted marked call", A_marked_call_to_a_mut_fn_inside_a_mut_fn_is_accepted),
            ], cancellationToken);

    private static async Task Bare_mut_calls_require_the_marker_and_a_mut_receiver_function(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("missing mut on bare call",
                Counter,
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Diagnostic refused = Only(file, DiagnosticCodes.MutMissingAtCall);
                    Check.Equal(9, refused.Location.Start.Line, "the bare call's line");
                    Check.Contains("'bump'", refused.Message);
                    Check.True(refused.Fixes.Single().IsMachineSafe, "adding mut is safe");
                    string fixedText = ApplySafeFixes(file);
                    Check.Contains("        mut bump()", fixedText);
                    Accepted(CheckText(fixedText));
                }),
            ("mut in a read-only function",
                "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    fn look() {\n        mut bump()\n    }\n}\n",
                static source =>
                {
                    Diagnostic refused = RejectedWith(source, DiagnosticCodes.CannotChange);
                    Check.Equal(9, refused.Location.Start.Line, "the call's line");
                    Check.Contains("only another 'mut fn'", refused.Message);
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    private static async Task A_marked_call_to_a_mut_fn_inside_a_mut_fn_is_accepted(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(MarkedCounter + "fn main() {\n    var c = Counter(count: 0)\n    mut c.many(2)\n    print(\"{c.count}\")\n}\n"));
    }
}
