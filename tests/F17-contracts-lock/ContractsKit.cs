using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Contracts;

internal static class ContractsKit
{
    public static readonly string Note = new('/', 2);

    public static readonly string Clamp =
        Note + " Keeps a number inside the range from low to high.\nfn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n"
        + "    ensures result >= low and result <= high\n{\n    if n < low {\n        return low\n    }\n    if n > high {\n        return high\n    }\n    return n\n}\n";

    public const string Halving = "fn half(n: Int) -> Int\n    requires n >= 0\n    ensures result * 2 <= n\n{\n    return n / 2\n}\n";

    public const string Maths = "foreign \"System.Math\" {\n    fn Max(a: Int, b: Int) -> Int\n}\n\n";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F17-contracts-lock", "Samples", name);

    public static async Task<string> CopySampleAsync(CliKit kit, string name, CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath(name), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(name, text, cancellationToken).ConfigureAwait(false);
        return text;
    }

    public static ContractSheet Sheet(string source, string path = "f17.agni") =>
        SheetBuilder.Build(Parser.Parse(new SourceFile(path, source)));

    public static ContractSheet Sheet(string source, Verdict verdict) =>
        SheetBuilder.Build(Parser.Parse(new SourceFile("f17.agni", source)), _ => verdict);

    public static ContractSheet CheckedSheet(string source, string path = "f17.agni")
    {
        SyntaxTree tree = Parser.Parse(new SourceFile(path, source));
        CheckedFile file = Checker.Check(tree);
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        return SheetBuilder.Build(tree, null, null, file);
    }

    public static IReadOnlyList<Diagnostic> CheckedLocked(string approvedSource, string nowSource) =>
        CheckedLockAgainst(BaselineJson(CheckedSheet(approvedSource)), nowSource);

    public static IReadOnlyList<Diagnostic> CheckedLockAgainst(string baselineJson, string nowSource)
    {
        var file = new SourceFile("f17.agni", nowSource);
        SyntaxTree tree = Parser.Parse(file);
        CheckedFile checkedFile = Checker.Check(tree);
        Check.True(!checkedFile.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(checkedFile.AllDiagnostics));
        return ApprovalLock.Compare(SheetBuilder.Build(tree, null, null, checkedFile), Approved(baselineJson), file);
    }

    public static string Reading(string ensures)
    {
        ContractSheet sheet = Sheet("fn f(n: Int, low: Int, high: Int) -> Int\n    ensures " + ensures + "\n{\n    return n\n}\n");
        return sheet.Functions[0].Promises[0].Reading;
    }

    public static string BaselineJson(ContractSheet sheet)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            SheetOutput.Write(writer, sheet);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static Baseline Approved(string json)
    {
        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(json);
        Check.True(baseline is not null, "the baseline reads: " + string.Join("; ", problems));
        return baseline!;
    }

    public static IReadOnlyList<Diagnostic> Locked(string approvedSource, string nowSource) =>
        LockAgainst(BaselineJson(Sheet(approvedSource)), nowSource);

    public static IReadOnlyList<Diagnostic> LockAgainst(string baselineJson, string nowSource)
    {
        var file = new SourceFile("f17.agni", nowSource);
        return ApprovalLock.Compare(SheetBuilder.Build(Parser.Parse(file)), Approved(baselineJson), file);
    }

    public static Diagnostic Only(IReadOnlyList<Diagnostic> diagnostics, DiagnosticCodeInfo code)
    {
        Check.Equal(
            code.Code,
            string.Join(", ", diagnostics.Select(d => d.Code)),
            "the lock reports exactly one " + code.Code);
        return diagnostics[0];
    }

    public static string Underlined(Diagnostic diagnostic) =>
        diagnostic.Location.File.Text.Substring(diagnostic.Location.Span.Start, diagnostic.Location.Span.Length);
}
