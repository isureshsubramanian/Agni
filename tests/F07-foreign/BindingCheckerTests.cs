using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Foreign;

internal static class BindingCheckerTests
{
    [Test(Smoke = true)]
    private static Task Dotnet_binding_checks_report_matches_and_offer_corrections(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("matched .NET methods", Matching_bindings_are_accepted_and_record_the_real_method),
                ("name and signature diagnostics", Binding_name_and_signature_errors_include_guidance),
            ],
            cancellationToken);

    private static async Task Matching_bindings_are_accepted_and_record_the_real_method(CancellationToken cancellationToken)
    {
        string text = BindingKit.MathBlock
            + "foreign \"System.IO.File\" {\n    fn Exists(path: Text) -> Bool\n    fn WriteAllText(path: Text, contents: Text)\n}\n"
            + "fn main() {\n    print(\"{Max(1, 2)} {Exists(\"x\")}\")\n}\n";
        CheckedFile file = await BindingKit.AcceptedAsync(text, cancellationToken).ConfigureAwait(false);
        await BindingKit.AcceptedAsync(
            "foreign \"System.Text.Json.Serialization.Metadata.JsonPropertyInfoValues`1\" {\n    type Props<T>\n    fn IsProperty<T>(p: Props<T>) -> Bool\n}\n",
            cancellationToken).ConfigureAwait(false);
        ForeignBinding max = file.Bindings.Single(b => b.MemberName == "Max");
        Check.Equal("System.Math.Max(System.Int64, System.Int64)", max.Describe());
        Check.Equal(AgniType.IntType, max.ReturnType);
        Check.True(max.IsComparedWithDotnet && max.LibraryName is { Length: > 0 }, "compared with .NET and the defining library is known");
        ForeignBinding write = file.Bindings.Single(b => b.MemberName == "WriteAllText");
        Check.Equal(AgniType.Nothing, write.ReturnType);
    }

    private static async Task Binding_name_and_signature_errors_include_guidance(CancellationToken cancellationToken)
    {
        (string Label, string Source, DiagnosticCodeInfo Code, string[] Messages, string? Replacement, bool? MachineSafe)[] rows =
        [
            ("object opaque declaration", "foreign \"System.Object\" {\n    type OpaqueObject\n}\n",
                DiagnosticCodes.ForeignObjectDeclarationWrong, ["supported .NET class or interface"], null, null),
            ("object member with unsupported parameter types", "foreign \"System.Object\" {\n    fn ReferenceEquals(a: Text, b: Text) -> Bool\n}\n",
                DiagnosticCodes.ForeignNoMatchingOverload, ["ReferenceEquals"], null, null),
            ("init accessor", "foreign \"System.Text.Json.Serialization.Metadata.JsonPropertyInfoValues`1\" {\n    type Props<T>\n    fn set_IsProperty<T>(p: Props<T>, enabled: Bool)\n}\n",
                DiagnosticCodes.ForeignGenericBinding, ["set_IsProperty", "init-only"], null, null),
            ("type name case", "foreign \"System.math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n",
                DiagnosticCodes.ForeignTypeNotFound, ["System.Math"], "\"System.Math\"", null),
            ("misspelled member", "foreign \"System.Math\" {\n    fn Maxx(a: Int, b: Int) -> Int\n}\n",
                DiagnosticCodes.ForeignMemberNotFound, ["Did you mean 'Max'?"], "Max", false),
            ("mixed parameter types", "foreign \"System.Math\" {\n    fn Max(a: Int, b: Float) -> Int\n}\n",
                DiagnosticCodes.ForeignNoMatchingOverload,
                ["'fn Max(val1: Int, val2: Int) -> Int'", "other forms use .NET types that have no Agni type yet"], null, null),
            ("single overload", "foreign \"System.IO.File\" {\n    fn Exists(path: Int) -> Bool\n}\n",
                DiagnosticCodes.ForeignNoMatchingOverload, [], "Exists(path: Text) -> Bool", null),
            ("wrong result", "foreign \"System.Math\" {\n    fn Min(a: Int, b: Int) -> Float\n}\n",
                DiagnosticCodes.ForeignReturnTypeWrong, ["gives back System.Int64, which is Int in Agni"], " -> Int", null),
            ("void result", "foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text) -> Bool\n}\n",
                DiagnosticCodes.ForeignReturnTypeWrong, ["gives back nothing"], string.Empty, null),
            ("nullable result", "foreign \"System.Environment\" {\n    fn GetEnvironmentVariable(name: Text) -> Text\n}\n",
                DiagnosticCodes.ForeignResultMayBeAbsent, ["may give back no value"], "?", null),
        ];
        foreach (var row in rows)
        {
            try
            {
                Diagnostic diagnostic = await BindingKit.RejectedWithAsync(row.Source, row.Code, cancellationToken).ConfigureAwait(false);
                foreach (string message in row.Messages)
                {
                    Check.Contains(message, diagnostic.Message);
                }

                if (row.Replacement is string replacement)
                {
                    Check.Equal(replacement, diagnostic.Fixes!.Single().Edits.Single().Replacement);
                }

                if (row.MachineSafe is bool machineSafe)
                {
                    Check.Equal(machineSafe, diagnostic.Fixes!.Single().IsMachineSafe, "renaming a binding also needs its calls renamed");
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static Task Binding_declaration_and_call_diagnostics(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("foreign failure type", A_failure_type_other_than_ForeignError_is_AGNI2205),
                ("duplicate name", Two_bindings_with_one_name_are_AGNI2206),
                ("receiver and static property shapes", Instance_methods_need_a_receiver_and_Int16_binds_as_Int),
                ("missing reference libraries", Without_reference_libraries_the_check_warns_AGNI2207),
                ("binding call diagnostics", Calls_to_a_binding_are_checked_like_calls_to_functions),
            ],
            cancellationToken);

    private static async Task A_failure_type_other_than_ForeignError_is_AGNI2205(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync("foreign \"System.IO.File\" {\n    fn ReadAllText(path: Text) -> Result<Text, Text>\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.ForeignFailureType.Code], file.AllDiagnostics.Select(d => d.Code));
    }

    private static async Task Two_bindings_with_one_name_are_AGNI2206(CancellationToken cancellationToken)
    {
        Diagnostic d = await BindingKit.RejectedWithAsync(
            "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n    fn Max(a: Float, b: Float) -> Float\n}\n",
            DiagnosticCodes.ForeignBindingNamedTwice,
            cancellationToken).ConfigureAwait(false);
        Check.Equal(3, d.Location.Start.Line);
    }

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

    private static async Task Calls_to_a_binding_are_checked_like_calls_to_functions(CancellationToken cancellationToken)
    {
        CheckedFile file = await BindingKit.CheckAsync(BindingKit.MathBlock + "fn main() {\n    let x = Max(1, 2.5)\n    Sqrt(2.0)\n}\n", cancellationToken).ConfigureAwait(false);
        Check.SameItems([DiagnosticCodes.IntAndFloatMixed.Code, DiagnosticCodes.UnusedResult.Code], file.AllDiagnostics.Select(d => d.Code));
    }

    private static async Task Instance_methods_need_a_receiver_and_Int16_binds_as_Int(CancellationToken cancellationToken)
    {
        Diagnostic instance = await BindingKit.RejectedWithAsync("foreign \"System.String\" {\n    fn ToUpperInvariant() -> Text\n}\n", DiagnosticCodes.ForeignNoMatchingOverload, cancellationToken).ConfigureAwait(false);
        Check.Contains("instance method", instance.Message);
        Diagnostic property = await BindingKit.RejectedWithAsync("foreign \"System.Environment\" {\n    fn NewLine() -> Text\n}\n", DiagnosticCodes.NotYetSupported, cancellationToken).ConfigureAwait(false);
        Check.Contains("static property", property.Message);
        await BindingKit.AcceptedAsync("foreign \"System.Convert\" {\n    fn ToInt16(text: Text) -> Int\n}\n", cancellationToken).ConfigureAwait(false);
    }
}
