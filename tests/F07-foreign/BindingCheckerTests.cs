using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingCheckerTests
{
    [Test(Smoke = true)]
    private static async Task Matching_bindings_are_accepted_and_record_the_real_method(CancellationToken cancellationToken)
    {
        string text = BindingKit.MathBlock
            + "foreign \"System.IO.File\" {\n    fn Exists(path: Text) -> Bool\n    fn WriteAllText(path: Text, contents: Text)\n}\n"
            + "fn main() {\n    print(\"{Max(1, 2)} {Exists(\"x\")}\")\n}\n";
        CheckedFile file = await BindingKit.AcceptedAsync(text, cancellationToken).ConfigureAwait(false);
        ForeignBinding max = file.Bindings.Single(b => b.MemberName == "Max");
        Check.Equal("System.Math.Max(System.Int64, System.Int64)", max.Describe());
        Check.Equal(AgniType.IntType, max.ReturnType);
        Check.True(max.IsComparedWithDotnet && max.LibraryName is { Length: > 0 }, "compared with .NET and the defining library is known");
        ForeignBinding write = file.Bindings.Single(b => b.MemberName == "WriteAllText");
        Check.Equal(AgniType.Nothing, write.ReturnType);
    }

    [Test]
    private static async Task A_missing_type_is_AGNI2200_with_the_close_name(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n", DiagnosticCodes.ForeignTypeNotFound, cancellationToken).ConfigureAwait(false);
        Check.Contains("System.Math", d.Message);
        Check.Equal("\"System.Math\"", d.Fixes!.Single().Edits.Single().Replacement);
    }

    [Test(Smoke = true)]
    private static async Task A_missing_member_is_AGNI2201_with_the_close_name(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.Math\" {\n    fn Maxx(a: Int, b: Int) -> Int\n}\n", DiagnosticCodes.ForeignMemberNotFound, cancellationToken).ConfigureAwait(false);
        Check.Contains("Did you mean 'Max'?", d.Message);
        Check.Equal("Max", d.Fixes!.Single().Edits.Single().Replacement);
        Check.True(!d.Fixes!.Single().IsMachineSafe, "renaming a binding also needs its calls renamed, so it is not machine-safe");
    }

    [Test(Smoke = true)]
    private static async Task Wrong_parameter_types_are_AGNI2202_and_list_what_can_be_bound(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.Math\" {\n    fn Max(a: Int, b: Float) -> Int\n}\n", DiagnosticCodes.ForeignNoMatchingOverload, cancellationToken).ConfigureAwait(false);
        Check.Contains("'fn Max(val1: Int, val2: Int) -> Int'", d.Message);
        Check.Contains("other forms use .NET types that have no Agni type yet", d.Message);
    }

    [Test]
    private static async Task With_one_possible_method_AGNI2202_offers_the_matching_line(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.IO.File\" {\n    fn Exists(path: Int) -> Bool\n}\n", DiagnosticCodes.ForeignNoMatchingOverload, cancellationToken).ConfigureAwait(false);
        Check.Equal("Exists(path: Text) -> Bool", d.Fixes!.Single().Edits.Single().Replacement);
    }

    [Test]
    private static async Task A_wrong_result_type_is_AGNI2203(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.Math\" {\n    fn Min(a: Int, b: Int) -> Float\n}\n", DiagnosticCodes.ForeignReturnTypeWrong, cancellationToken).ConfigureAwait(false);
        Check.Contains("gives back System.Int64, which is Int in Agni", d.Message);
        Check.Equal(" -> Int", d.Fixes!.Single().Edits.Single().Replacement);
        Diagnostic nothing = await BindingKit.RejectedWithAsync("foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text) -> Bool\n}\n", DiagnosticCodes.ForeignReturnTypeWrong, cancellationToken).ConfigureAwait(false);
        Check.Contains("gives back nothing", nothing.Message);
        Check.Equal(string.Empty, nothing.Fixes!.Single().Edits.Single().Replacement);
    }

    [Test]
    private static async Task A_result_that_may_be_null_must_be_marked_AGNI2204(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync("foreign \"System.Environment\" {\n    fn GetEnvironmentVariable(name: Text) -> Text\n}\n", DiagnosticCodes.ForeignResultMayBeAbsent, cancellationToken).ConfigureAwait(false);
        Check.Contains("may give back no value", d.Message);
        Check.Equal("?", d.Fixes!.Single().Edits.Single().Replacement);
    }

    [Test]
    private static async Task A_failure_type_other_than_ForeignError_is_AGNI2205(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync("foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Text, Text>\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.ForeignFailureType.Code], file.AllDiagnostics.Select(d => d.Code));
    }

    [Test]
    private static async Task Two_bindings_with_one_name_are_AGNI2206(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync(
            "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Max(a: Float, b: Float) -> Float\n}\n",
            DiagnosticCodes.ForeignBindingNamedTwice,
            cancellationToken).ConfigureAwait(false);
        Check.Equal(3, d.Location.Start.Line);
    }

    [Test]
    private static async Task Without_reference_libraries_the_check_warns_AGNI2207(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckerKit.CheckText(BindingKit.MathBlock + "fn main() {\n    print(\"{Max(1, 2)}\")\n}\n");
        Diagnostic only = file.AllDiagnostics.Single();
        Check.Equal(DiagnosticCodes.ForeignNotCompared.Code, only.Code);
        Check.Equal(Severity.Warning, only.Severity);
        Check.True(!file.HasErrors, "a warning does not stop the build");
        Check.True(!file.Bindings.Single(b => b.MemberName == "Max").IsComparedWithDotnet, "not compared");
    }

    [Test]
    private static async Task Calls_to_a_binding_are_checked_like_calls_to_functions(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync(BindingKit.MathBlock + "fn main() {\n    let x = Max(1, 2.5)\n    Sqrt(2.0)\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.IntAndFloatMixed.Code, DiagnosticCodes.UnusedResult.Code], file.AllDiagnostics.Select(d => d.Code));
    }

    [Test]
    private static async Task Instance_methods_properties_and_Int16_wait_with_not_yet_supported(CancellationToken cancellationToken)
    {
        Diagnostic instance = await BindingKit.RejectedWithAsync("foreign \"System.String\" {\n    fn ToUpperInvariant() -> Text\n}\n", DiagnosticCodes.NotYetSupported, cancellationToken).ConfigureAwait(false);
        Check.Contains("instance method", instance.Message);
        Diagnostic property = await BindingKit.RejectedWithAsync("foreign \"System.Environment\" {\n    fn NewLine() -> Text\n}\n", DiagnosticCodes.NotYetSupported, cancellationToken).ConfigureAwait(false);
        Check.Contains("property", property.Message);
        Diagnostic int16 = await BindingKit.RejectedWithAsync("foreign \"System.Convert\" {\n    fn ToInt16(text: Text) -> Int\n}\n", DiagnosticCodes.NotYetSupported, cancellationToken).ConfigureAwait(false);
        Check.Contains("System.Int16, which has no Agni type yet", int16.Message);
    }
}
