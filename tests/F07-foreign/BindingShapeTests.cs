using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingShapeTests
{
    [Test(Smoke = true)]
    private static Task Foreign_result_forms_match_dotnet_signatures(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("design example", The_design_example_is_compared_with_dotnet_and_gives_a_failure_value),
                ("explicit result form", A_result_form_is_still_compared_with_dotnet),
                ("void success", Nothing_inside_Result_matches_a_method_that_gives_nothing),
            ],
            cancellationToken);

    private static async Task The_design_example_is_compared_with_dotnet_and_gives_a_failure_value(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.AcceptedAsync(
            "foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Text, ForeignError>\n}\n\n"
            + "fn load(path: Text) -> Result<Text, ForeignError> {\n    let text = ReadAllText(path)?\n    return Ok(text)\n}\n",
            cancellationToken).ConfigureAwait(false);
        ForeignBinding binding = file.Bindings.Single();
        Check.True(binding.IsComparedWithDotnet && binding.NeedsFailureValues, "compared with .NET and gives a failure value");
    }

    private static async Task A_result_form_is_still_compared_with_dotnet(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync("foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Float, ForeignError>\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.ForeignReturnTypeWrong.Code], file.AllDiagnostics.Select(d => d.Code));
        Check.Equal("Text", file.AllDiagnostics.First().Fixes!.Single().Edits.Single().Replacement);
    }

    private static async Task Nothing_inside_Result_matches_a_method_that_gives_nothing(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.AcceptedAsync(
            "foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text) -> Result<Nothing, ForeignError>\n}\n",
            cancellationToken).ConfigureAwait(false);
        Check.True(file.Bindings.Single().IsComparedWithDotnet, "it matches the .NET method");
    }

    [Test]
    private static async Task A_result_that_may_be_absent_must_be_handled_where_it_is_used(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync(
            "foreign \"System.Environment\" {\n    fn GetEnvironmentVariable(name: Text) -> Text?\n}\nfn main() {\n    let home: Text = GetEnvironmentVariable(\"HOME\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.AbsentValueNotHandled.Code], file.AllDiagnostics.Select(d => d.Code));
        Check.True(file.Bindings.Single().NeedsAbsentValues, "the binding is recorded as one that gives an absent value");
    }
}
