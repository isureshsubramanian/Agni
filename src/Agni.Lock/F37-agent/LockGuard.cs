using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Lock;

public sealed record LockGuardResult(IReadOnlyList<Diagnostic> Reasons, IReadOnlyList<string> Changes)
{
    public bool Refused => Reasons.Count > 0;
}

public static class LockGuard
{
    public const string DefaultPath = "program.agni";

    public static LockGuardResult Check(string before, string after, Baseline? baseline, string path = DefaultPath)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(path);
        var afterFile = new SourceFile(path, after);
        (ContractSheet beforeSheet, IReadOnlyList<Diagnostic> beforeErrors) = Build(new SourceFile(path, before));
        (ContractSheet afterSheet, IReadOnlyList<Diagnostic> afterErrors) = Build(afterFile);
        if (afterErrors.Count > 0)
        {
            return new LockGuardResult(afterErrors, Changes(beforeSheet, afterSheet));
        }

        if (baseline is null && beforeErrors.Count > 0)
        {
            return new LockGuardResult(beforeErrors, Changes(beforeSheet, afterSheet));
        }

        return Check(beforeSheet, afterSheet, afterFile, baseline);
    }

    public static LockGuardResult Check(ContractSheet before, ContractSheet after, SourceFile afterFile, Baseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(afterFile);
        if (baseline is null)
        {
            (Baseline? standIn, IReadOnlyList<string> problems) = BaselineOf(before);
            if (standIn is null)
            {
                return new LockGuardResult(
                    [new Diagnostic(
                        DiagnosticCodes.BaselineUnreadable.Code,
                        Severity.Error,
                        $"The contracts before the change cannot stand in as the approved ones: {string.Join("; ", problems)}. Nothing is approved until a person approves the file.",
                        new SourceLocation(afterFile, new TextSpan(0, 0)))],
                    Changes(before, after));
            }

            baseline = standIn;
        }

        IReadOnlyList<Diagnostic> reasons = ApprovalLock.Compare(after, baseline, afterFile);
        return new LockGuardResult(reasons, BaselineChanges.Describe(after, BaselineOf(before).Baseline, promise =>
            reasons.Any(d => d.Code == DiagnosticCodes.VerdictLowered.Code && d.Location.Span == promise.Span) ? "refused" : "allowed"));
    }

    private static IReadOnlyList<string> Changes(ContractSheet before, ContractSheet after) =>
        BaselineChanges.Describe(after, BaselineOf(before).Baseline, static _ => "refused");

    private static (ContractSheet Sheet, IReadOnlyList<Diagnostic> Errors) Build(SourceFile file)
    {
        SyntaxTree tree = Parser.Parse(file);
        CheckedFile checkedFile = Checker.Check(tree);
        Diagnostic[] errors = [.. checkedFile.AllDiagnostics.Where(static d => d.Severity == Severity.Error)];
        return errors.Length > 0 ? (SheetBuilder.Build(tree), errors) : (SheetBuilder.Build(tree, null, null, checkedFile), []);
    }

    private static (Baseline? Baseline, IReadOnlyList<string> Problems) BaselineOf(ContractSheet sheet)
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            writer.WriteStartObject();
            SheetOutput.Write(writer, sheet, forBaseline: true);
            writer.WriteEndObject();
        }

        return Baseline.Read(Encoding.UTF8.GetString(stream.ToArray()));
    }
}
