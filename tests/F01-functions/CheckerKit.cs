using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal static class CheckerKit
{
    public static readonly string IntentLine = new string('/', 2) + " Gives back a number.\n";

    public static CheckedFile CheckText(string text)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("test.agni", text));
        return Checker.Check(tree);
    }

    public static CheckedFile CheckBody(string statements) => CheckText("fn main() {\n" + statements + "\n}\n");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F01-functions", "Samples", $"checker-{name}.agni"), cancellationToken);

    public static string Codes(CheckedFile file) => string.Join(",", file.AllDiagnostics.Select(d => d.Code));

    public static void Accepted(CheckedFile file) =>
        Check.True(!file.AllDiagnostics.Any(), "expected no diagnostics but got:\n" + DiagnosticText.Format(file.AllDiagnostics));

    public static Diagnostic Only(CheckedFile file, DiagnosticCodeInfo code)
    {
        Check.True(
            file.AllDiagnostics.Count() == 1 && file.AllDiagnostics.First().Code == code.Code,
            $"expected exactly one {code.Code} but got:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return file.AllDiagnostics.First();
    }

    public static Diagnostic RejectedWith(string text, DiagnosticCodeInfo code) => Only(CheckText(text), code);

    public static Diagnostic BodyRejectedWith(string statements, DiagnosticCodeInfo code) => Only(CheckBody(statements), code);

    public static string Underlined(Diagnostic diagnostic) =>
        diagnostic.Location.File.Text.Substring(diagnostic.Location.Span.Start, diagnostic.Location.Span.Length);

    public static string ApplySafeFixes(CheckedFile file)
    {
        FixResult result = FixApplier.Apply(file.Tree.File, file.AllDiagnostics);
        Check.True(result.Succeeded, "fixes apply: " + string.Join("; ", result.Problems));
        Check.True(result.AppliedFixes > 0, "at least one machine-safe fix was applied");
        return result.Text;
    }

    public static SyntaxNode FirstOf(CheckedFile file, SyntaxKind kind) =>
        file.Tree.Root.DescendantNodesAndSelf().First(n => n.Kind == kind);
}
