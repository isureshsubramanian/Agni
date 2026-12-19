using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Ownership;

internal static class BareMutCallTests
{
    private const string Counter =
        "record Counter {\n    count: Int\n\n    mut fn bump() {\n        count += 1\n    }\n\n    mut fn twice() {\n        bump()\n    }\n}\n";

    [Test]
    private static async Task A_bare_call_to_a_mut_fn_inside_the_record_is_refused_not_silently_lost(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic refused = RejectedWith(Counter, DiagnosticCodes.NotYetSupported);
        Check.Equal(9, refused.Location.Start.Line, "the bare call's line");
        Check.Contains("'mut fn' 'bump'", refused.Message);
    }
}
