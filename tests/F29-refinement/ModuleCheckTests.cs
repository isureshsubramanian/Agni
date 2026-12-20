using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Refinement;

internal static class ModuleCheckTests
{
    [Test]
    private static Task Modules_check_public_declarations_and_reject_invalid_dependencies(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("qualified call", token => AcceptAsync("calls", 2, token)),
                ("shared transitive import", token => AcceptAsync("transitive", 3, token)),
                ("record type, construction and field", token => AcceptAsync("record", 2, token)),
                ("choice and cases", token => AcceptAsync("choice", 2, token)),
                ("range type, base and checked conversion", token => AcceptAsync("range", 2, token)),
                ("missing file", token => RejectAsync("missing", "app.agni", DiagnosticCodes.ModuleFileMissing, "pricing", token)),
                ("circle", token => RejectAsync("circle", "rates.agni", DiagnosticCodes.ModuleUseCircle, "app", token)),
                ("local collision", token => RejectAsync("local", "app.agni", DiagnosticCodes.ModuleNameConflict, "price", token)),
                ("local function named like a module", token => RejectAsync("local_function", "app.agni", DiagnosticCodes.ModuleNameConflict, "price", token)),
                ("module file named like a keyword", token => RejectAsync("keyword_module", "app.agni", DiagnosticCodes.MissingToken, "calc", token)),
                ("private record function", token => RejectAsync("private_member", "app.agni", DiagnosticCodes.ModuleMemberPrivate, "size", token, "price.agni")),
                ("private function", token => RejectAsync("private_function", "app.agni", DiagnosticCodes.ModuleMemberPrivate, "total", token, "price.agni")),
                ("private type", token => RejectAsync("private_type", "app.agni", DiagnosticCodes.ModuleMemberPrivate, "Item", token, "price.agni")),
                ("private type in public signature", token => RejectAsync("hidden_signature", "price.agni", DiagnosticCodes.PublicSignaturePrivateType, "Item", token, "price.agni")),
                ("proof file cannot be used at run time", token => RejectAsync("proof", "app.agni", DiagnosticCodes.DependsOnProofFile, "price", token)),
            ],
            cancellationToken);

    [Test]
    private static Task Cross_file_errors_keep_their_source_locations(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("dependency body error", token => RejectAsync("bad_body", "price.agni", DiagnosticCodes.TypeMismatch, "\"one\"", token)),
                ("dependency header error", token => RejectAsync("bad_header", "price.agni", DiagnosticCodes.UnknownType, "Bogus", token)),
                ("duplicate main", token => RejectAsync("two_mains", "price.agni", DiagnosticCodes.FunctionDeclaredTwice, "main", token, relatedFile: "app.agni")),
                ("call argument count", token => RejectAsync("bad_argument", "app.agni", DiagnosticCodes.WrongArgumentCount, "()", token, relatedFile: "price.agni")),
                ("imported range rule", token => RejectAsync("bad_range", "app.agni", DiagnosticCodes.WrittenValueBreaksRule, "0", token, relatedFile: "price.agni")),
                ("imported effect in a promise", token => RejectAsync("effect", "app.agni", DiagnosticCodes.PromiseHasSideEffect, "audit", token)),
            ],
            cancellationToken);

    private static Task<CheckedProgram> LoadAsync(string folder, CancellationToken cancellationToken) =>
        ProgramLoader.LoadAsync(Path.Combine(Repo.Root, "tests", "F29-refinement", "Samples", folder, "app.agni"), cancellationToken);

    private static async Task AcceptAsync(string folder, int modules, CancellationToken cancellationToken)
    {
        CheckedProgram program = await LoadAsync(folder, cancellationToken).ConfigureAwait(false);
        Check.True(!program.HasErrors, string.Join("\n", program.AllDiagnostics.Select(diagnostic => diagnostic.Code + " " + diagnostic.Message)));
        Check.Equal(modules, program.Files.Count);
        Check.True(ReferenceEquals(program.EntryFile, program.Files["app"]), "the entry file is the checked app module");
    }

    private static async Task RejectAsync(string folder, string file, DiagnosticCodeInfo code, string span, CancellationToken cancellationToken,
        string? fixFile = null, string? relatedFile = null)
    {
        CheckedProgram program = await LoadAsync(folder, cancellationToken).ConfigureAwait(false);
        Diagnostic[] errors = [.. program.AllDiagnostics.Where(diagnostic => diagnostic.Severity == Severity.Error)];
        Check.Equal(1, errors.Length, string.Join("\n", errors.Select(diagnostic => diagnostic.Code + " " + diagnostic.Message)));
        Diagnostic error = errors[0];
        Check.Equal(code.Code, error.Code, error.Message);
        Check.Equal(file, Path.GetFileName(error.Location.File.Path));
        Check.Equal(span, error.Location.File.Text.Substring(error.Location.Span.Start, error.Location.Span.Length));
        if (fixFile is not null)
        {
            SuggestedFix fix = error.Fixes.Single();
            Check.True(!fix.IsMachineSafe, "publishing changes the module API");
            TextEdit edit = fix.Edits.Single();
            Check.Equal(fixFile, Path.GetFileName(edit.Location.File.Path));
            Check.Equal("pub ", edit.Replacement);
        }

        if (relatedFile is not null)
        {
            Check.Equal(relatedFile, Path.GetFileName(error.Related.Single().Location.File.Path));
        }
    }
}
