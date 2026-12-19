using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class ContractsCommand
{
    public const string Detail =
        "Lists every function's first line and promises, each with a plain reading, and every .NET binding, which Agni takes on trust. "
        + "The code inside the functions is not shown. With --json the sheet is written as JSON. --approve writes the sheet as "
        + "name.baseline.json next to the file and lists what changed since the old baseline; it is the person's approval, so an AI "
        + "agent never runs it, and the reviewed commit stays the real approval. While that file exists, agni check, build "
        + "and run refuse a changed, new or removed promise, a new .NET binding, more taken on trust, or a lower verdict until a "
        + "person approves the new sheet.";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, bool json, bool approve, string? by, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        (CheckedFile checkedFile, ContractSheet? sheet) = await SheetAsync(source, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (sheet is null)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
                await error.WriteLineAsync(
                    (SingleFileCommands.Summary(source.Path, diagnostics, []) + " The contract sheet is listed once the file has no errors.").AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        if (approve)
        {
            return await ApproveAsync(source, sheet, diagnostics, json, by, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (json)
        {
            await output.WriteLineAsync(Json(source.Path, sheet, diagnostics).AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync(SheetOutput.Text(sheet).AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<int> ApproveAsync(
        SingleFileCommands.SourceInput source,
        ContractSheet sheet,
        Diagnostic[] diagnostics,
        bool json,
        string? by,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(source.Path);
        Baseline? old = null;
        string note = string.Empty;
        if (File.Exists(path))
        {
            (old, IReadOnlyList<string> problems) = Baseline.Read(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            if (old is null)
            {
                note = $"The old baseline {Path.GetFileName(path)} could not be used ({string.Join("; ", problems)}), so every promise counts as new, and any list of important functions or re-review flags in it is not carried over.";
            }
        }

        if ((by is not null && !NamedApprovals.Valid(by)) || (old?.Important.Count > 0 && by is null))
        {
            var diagnostic = new Diagnostic("AGNI3102", Severity.Error,
                "Use --approve --by <name>; the name must be nonempty, at most 100 characters, and contain no control characters.",
                new SourceLocation(new SourceFile(source.Path, source.Text), new TextSpan(0, 0)));
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "errors", ExitCodes.Failures, [diagnostic], [], _ => { }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, [diagnostic], [], cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        ContractSheet approved = ApprovalLock.Accept(sheet, old);
        var approvals = NamedApprovals.Accept(approved, old, by?.Trim());
        var flags = (old?.Flags ?? []).Where(f => approvals.TryGetValue(f.Function, out var names) && names.Count < 2).ToArray();
        IReadOnlyList<string> changes = [.. BaselineChanges.Describe(approved, old), .. Importance.Cleared(old is null ? null : old with { Flags = [.. old.Flags.Except(flags)] })];
        string text = Json(source.Path, approved, diagnostics, old?.Important ?? []).TrimEnd('\n', '\r') + "\n";
        var root = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        root["approvals"] = JsonSerializer.SerializeToNode(approvals);
        root["reReview"] = JsonSerializer.SerializeToNode(flags.Select(f => new { function = f.Function, promise = f.Promise, stop = f.Stop }));
        text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        await File.WriteAllBytesAsync(path, new UTF8Encoding(false).GetBytes(text), cancellationToken).ConfigureAwait(false);
        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "approved", ExitCodes.Success, diagnostics, [], w =>
            {
                w.WriteString("baseline", path);
                w.WriteBoolean("hadBaseline", old is not null);
                w.WriteNumber("assumptionCount", approved.AssumptionCount);
                w.WriteStartArray("changes");
                foreach (string change in changes)
                {
                    w.WriteStringValue(change);
                }

                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        var report = new StringBuilder();
        report.Append(old is null ? "Approved. Wrote the first baseline " : "Approved. Wrote the baseline ").Append(path).Append('\n');
        if (note.Length > 0)
        {
            report.Append(note).Append('\n');
        }

        if (changes.Count == 0)
        {
            report.Append("Nothing changed since the old baseline.\n");
        }
        else
        {
            report.Append("Changes since the old baseline:\n");
            foreach (string change in changes)
            {
                report.Append("  ").Append(change).Append('\n');
            }
        }

        report.Append(System.Globalization.CultureInfo.InvariantCulture, $"Taken on trust: {approved.AssumptionCount}.");
        await output.WriteLineAsync(report.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<(CheckedFile File, ContractSheet? Sheet)> SheetAsync(
        SingleFileCommands.SourceInput source, CancellationToken cancellationToken)
    {
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, source.Text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken)
            .ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            return (checkedFile, null);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(program, cancellationToken).ConfigureAwait(false);
        ContractSheet sheet = await DeepWork.RunAsync(() => SheetBuilder.Build(tree, VerifyCommand.VerdictOf(report)), cancellationToken).ConfigureAwait(false);
        return (checkedFile, WithBroken(sheet, report));
    }

    private static ContractSheet WithBroken(ContractSheet sheet, VerificationReport report)
    {
        var broken = new Dictionary<TextSpan, string>();
        foreach (PromiseVerdict promise in report.Promises)
        {
            if (promise.Counterexample is { } found)
            {
                broken.TryAdd(promise.Promise.Span, VerifyCommand.Inputs(found));
            }
        }

        if (broken.Count == 0)
        {
            return sheet;
        }

        return sheet with
        {
            Functions = [.. sheet.Functions.Select(f => f with
            {
                Promises = [.. f.Promises.Select(p => broken.TryGetValue(p.Span, out string? inputs) ? p with { Broken = inputs } : p)],
            })],
        };
    }

    public static async Task<IReadOnlyList<Diagnostic>> LockAsync(SingleFileCommands.SourceInput source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!File.Exists(Baseline.PathFor(source.Path)))
        {
            return [];
        }

        (CheckedFile checkedFile, ContractSheet? sheet) = await SheetAsync(source, cancellationToken).ConfigureAwait(false);
        return sheet is null ? [] : await ApprovalLock.CheckAsync(sheet, checkedFile.Tree.File, cancellationToken).ConfigureAwait(false);
    }

    private static string Json(string path, ContractSheet sheet, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? important = null)
    {
        using var stream = new MemoryStream();
        var options = new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" };
        using (var writer = new Utf8JsonWriter(stream, options))
        {
            writer.WriteStartObject();
            writer.WriteString("command", "contracts");
            writer.WriteBoolean("ok", true);
            writer.WriteString("status", "listed");
            writer.WriteString("file", path);
            writer.WriteNumber("exitCode", ExitCodes.Success);
            SheetOutput.Write(writer, sheet);
            Importance.WriteImportant(writer, important ?? []);
            writer.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
            writer.WriteStartArray("diagnostics");
            foreach (Diagnostic diagnostic in diagnostics)
            {
                DiagnosticJson.WriteDiagnostic(writer, diagnostic);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("problems");
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
