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
                ("private types in public declarations", Public_declarations_reject_private_types),
                ("qualified call", token => AcceptAsync("calls", 2, token)),
                ("shared transitive import", token => AcceptAsync("transitive", 3, token)),
                ("record type, construction and field", token => AcceptAsync("record", 2, token)),
                ("fully qualified pattern", Fully_qualified_patterns_suggest_the_bare_case),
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
                ("qualified patterns and types of the same name", Qualified_patterns_and_distinct_module_types_report_clear_diagnostics),
                ("dependency body error", token => RejectAsync("bad_body", "price.agni", DiagnosticCodes.TypeMismatch, "\"one\"", token)),
                ("dependency header error", token => RejectAsync("bad_header", "price.agni", DiagnosticCodes.UnknownType, "Bogus", token)),
                ("duplicate main", token => RejectAsync("two_mains", "price.agni", DiagnosticCodes.FunctionDeclaredTwice, "main", token, relatedFile: "app.agni")),
                ("call argument count", token => RejectAsync("bad_argument", "app.agni", DiagnosticCodes.WrongArgumentCount, "()", token, relatedFile: "price.agni")),
                ("imported range rule", token => RejectAsync("bad_range", "app.agni", DiagnosticCodes.WrittenValueBreaksRule, "0", token, relatedFile: "price.agni")),
                ("imported effect in a promise", token => RejectAsync("effect", "app.agni", DiagnosticCodes.PromiseHasSideEffect, "audit", token)),
            ],
            cancellationToken);

    private static Task Public_declarations_reject_private_types(CancellationToken cancellationToken)
    {
        string note = Agni.Tests.Functions.CheckerKit.IntentLine;
        (string Label, string Source, bool Reject, string Span)[] rows =
        [
            ("private record in public record field", "record P { x: Int }\npub record R { p: P }\n", true, "P"),
            ("private record in public choice case", "record P { x: Int }\npub choice C { A(p: P) }\n", true, "P"),
            ("private record in public interface member", "record P { x: Int }\npub interface I {\n    " + note + "    fn a(p: P) -> Int\n}\n", true, "P"),
            ("private choice in public interface result", "choice P { A, B }\npub interface I {\n    " + note + "    fn a() -> P\n}\n", true, "P"),
            ("private type nested inside generic public record", "record P { x: Int }\npub record Box<T> { item: T }\npub record R { box: Box<List<P?>> }\n", true, "P"),
            ("private interface limit on public function", "interface Pr { fn a() -> Int }\n" + note + "pub fn f<T: Pr>(x: T) -> Int { return x.a() }\n", true, "Pr"),
            ("private interface limit on public record", "interface Pr { fn a() -> Int }\npub record R<T: Pr> { x: T }\n", true, "Pr"),
            ("private interface limit on public choice", "interface Pr { fn a() -> Int }\npub choice C<T: Pr> { A(x: T) }\n", true, "Pr"),
            ("public types and private provider interface on public record", "interface Pr { fn a() -> Int }\npub record P: Pr {\n    x: Int\n    fn a() -> Int { return x }\n}\npub choice C { A(p: P) }\npub interface I {\n    " + note + "    fn make() -> C\n}\n", false, string.Empty),
        ];
        return CaseRows.RunAsync(
            [.. rows.Select(row => (row.Label, (Func<CancellationToken, Task>)(token =>
            {
                token.ThrowIfCancellationRequested();
                CheckedFile file = Agni.Tests.Functions.CheckerKit.CheckText(row.Source);
                if (!row.Reject)
                {
                    Agni.Tests.Functions.CheckerKit.Accepted(file);
                    return Task.CompletedTask;
                }

                Diagnostic error = Agni.Tests.Functions.CheckerKit.Only(file, DiagnosticCodes.PublicSignaturePrivateType);
                Check.Equal(row.Span, Agni.Tests.Functions.CheckerKit.Underlined(error), row.Label);
                return Task.CompletedTask;
            })))],
            cancellationToken);
    }

    private static Task<CheckedProgram> LoadAsync(string folder, CancellationToken cancellationToken) =>
        ProgramLoader.LoadAsync(Path.Combine(Repo.Root, "tests", "F29-refinement", "Samples", folder, "app.agni"), cancellationToken);

    private static async Task Fully_qualified_patterns_suggest_the_bare_case(CancellationToken cancellationToken)
    {
        string entryPath = Path.Combine(Repo.Root, "app.agni");
        const string source = "use prices\nfn main() {\n    match prices.Red {\n        prices.Color.Red => print(\"r\")\n        else => print(\"o\")\n    }\n}\n";
        var prices = new Dictionary<string, string> { ["prices.agni"] = "pub choice Color { Red, Green(n: Int) }\n" };
        CheckedProgram fullyQualified = await ProgramLoader.LoadAsync(entryPath, source, cancellationToken, sources: prices).ConfigureAwait(false);
        Diagnostic fullError = fullyQualified.AllDiagnostics.Single(d => d.Severity == Severity.Error);
        Check.Contains("'Red'", fullError.Message);
        TextEdit edit = fullError.Fixes.Single().Edits.Single();
        string repaired = source.Remove(edit.Location.Span.Start, edit.Location.Span.Length).Insert(edit.Location.Span.Start, edit.Replacement);
        CheckedProgram bare = await ProgramLoader.LoadAsync(entryPath, repaired, cancellationToken, sources: prices).ConfigureAwait(false);
        Check.Equal(0, bare.AllDiagnostics.Count(d => d.Severity == Severity.Error), DiagnosticText.Format(bare.AllDiagnostics));
    }

    private static async Task Qualified_patterns_and_distinct_module_types_report_clear_diagnostics(CancellationToken cancellationToken)
    {
        string entryPath = Path.Combine(Repo.Root, "app.agni");
        CheckedProgram qualifiedPattern = await ProgramLoader.LoadAsync(
            entryPath,
            "use prices\nfn main() {\n    match prices.Red {\n        prices.Red => print(\"r\")\n        else => print(\"o\")\n    }\n}\n",
            cancellationToken,
            sources: new Dictionary<string, string> { ["prices.agni"] = "pub choice Color { Red, Green(n: Int) }\n" }).ConfigureAwait(false);
        Diagnostic[] patternErrors = [.. qualifiedPattern.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.Equal(1, patternErrors.Length, string.Join("\n", patternErrors.Select(d => d.Code + " " + d.Message)));
        Check.Contains("Red", patternErrors[0].Message);

        CheckedProgram nestedQualified = await ProgramLoader.LoadAsync(
            entryPath,
            "use prices\nfn main() {\n    let c: prices.Color? = Some(prices.Green(n: 5))\n    match c {\n        Some(prices.Green(n)) => print(\"{n}\")\n        Some(prices.Red) => print(\"r\")\n        None => print(\"n\")\n    }\n}\n",
            cancellationToken,
            sources: new Dictionary<string, string> { ["prices.agni"] = "pub choice Color { Red, Green(n: Int) }\n" }).ConfigureAwait(false);
        Diagnostic[] nestedErrors = [.. nestedQualified.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.Equal(2, nestedErrors.Length, string.Join("\n", nestedErrors.Select(d => d.Code + " " + d.Message)));

        CheckedProgram distinctModules = await ProgramLoader.LoadAsync(
            entryPath,
            "use a\nuse b\nrecord Item { q: Int }\nfn main() {\n    let x: a.Item = b.Item(x: 1)\n    print(\"{a.Item(x: 1) == b.Item(x: 1)} {a.Item(x: 1) == Item(q: 0)} {x}\")\n}\n",
            cancellationToken,
            sources: new Dictionary<string, string>
            {
                ["a.agni"] = "pub record Item { x: Int }\n",
                ["b.agni"] = "pub record Item { x: Int }\n",
            }).ConfigureAwait(false);
        Diagnostic[] mismatchErrors = [.. distinctModules.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        Check.Equal(3, mismatchErrors.Length, string.Join("\n", mismatchErrors.Select(d => d.Code + " " + d.Message)));
        Check.Contains("a.Item", mismatchErrors[0].Message);
        Check.Contains("b.Item", mismatchErrors[0].Message);
        Check.Contains("a.Item", mismatchErrors[1].Message);
        Check.Contains("b.Item", mismatchErrors[1].Message);
        Check.Contains("a.Item", mismatchErrors[2].Message);
    }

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
