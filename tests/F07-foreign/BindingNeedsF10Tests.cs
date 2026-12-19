using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingNeedsF10Tests
{
    [Test(Smoke = true)]
    private static async Task The_design_example_is_compared_with_dotnet_then_waits_for_F10(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync(
            "foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Text, ForeignError>\n}\n",
            DiagnosticCodes.NotYetSupported,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("F10", d.Message);
        Check.Contains("it does match the .NET method", d.Message);
    }

    [Test]
    private static async Task A_result_form_is_still_compared_with_dotnet(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync("foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Float, ForeignError>\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.ForeignReturnTypeWrong.Code, DiagnosticCodes.NotYetSupported.Code], file.AllDiagnostics.Select(d => d.Code));
        Check.Equal("Text", file.AllDiagnostics.First().Fixes!.Single().Edits.Single().Replacement);
    }

    [Test]
    private static async Task Nothing_inside_Result_matches_a_method_that_gives_nothing(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync(
            "foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text) -> Result<Nothing, ForeignError>\n}\n",
            DiagnosticCodes.NotYetSupported,
            cancellationToken).ConfigureAwait(false);
        Check.Contains("it does match the .NET method", d.Message);
    }

    [Test]
    private static async Task A_result_that_may_be_absent_waits_for_F10_and_calls_do_not_cascade(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync(
            "foreign \"System.Environment\" {\n    fn GetEnvironmentVariable(name: Text) -> Text?\n}\nfn main() {\n    let home = GetEnvironmentVariable(\"HOME\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.NotYetSupported.Code], file.AllDiagnostics.Select(d => d.Code));
        Check.True(file.Bindings.Single().NeedsAbsentValues, "the binding is recorded as one that gives an absent value");
    }
}
