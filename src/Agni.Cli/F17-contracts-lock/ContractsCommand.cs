using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        "Lists every function's first line and promises, each with a plain reading, every .NET binding, which Agni takes on trust, "
        + "and the rules of the range types the functions use, also in plain words. "
        + "The code inside the functions is not shown. With --json the sheet is written as JSON. --approve writes the sheet as "
        + "name.baseline.json next to the file and lists what changed since the old baseline; it is the person's approval, so an AI "
        + "agent never runs it, and the reviewed commit stays the real approval. While that file exists, agni check, build "
        + "and run refuse a changed, new or removed promise or type rule, a new .NET binding, more taken on trust, or a lower verdict until a "
        + "person approves the new sheet. Open re-review flags refuse --approve. After re-reading, a person uses --clear <function>; "
        + "important functions need current specification checks, a second opinion, and --by <name> from two different people. "
        + "Use --seen <finding id> with --approve --by <name> after reading a finding. Agents never pass --clear.";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, bool json, bool approve, string? clear, string? by, string? seen, TextWriter output, TextWriter error, CancellationToken cancellationToken)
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

        if (clear is not null)
        {
            return await ClearAsync(source, sheet, clear, approve, json, by, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (approve)
        {
            return await ApproveAsync(source, checkedFile.Tree, sheet, diagnostics, json, by, seen, output, error, cancellationToken).ConfigureAwait(false);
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

    private static async Task<int> RefuseAsync(
        SingleFileCommands.SourceInput source, string code, string message, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var diagnostic = new Diagnostic(code, Severity.Error, message,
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

    private static async Task<int> ClearAsync(
        SingleFileCommands.SourceInput source, ContractSheet sheet, string function, bool approve, bool json, string? by,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(source.Path);
        string text = File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false) : "{}";
        (Baseline? baseline, _) = Baseline.Read(text);
        string? problem = approve ? "Clearing and approving are separate. Use --clear without --approve."
            : !sheet.Functions.Any(f => f.Name == function) ? $"Unknown function {function}."
            : baseline is null ? "No usable baseline; restore the reviewed baseline before clearing."
            : !baseline.Flags.Any(f => f.Function == function) ? $"Function {function} has no re-review flags." : null;
        if (problem is not null)
        {
            return await RefuseAsync(source, "AGNI3103", problem, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        bool important = baseline!.Important.Contains(function, StringComparer.Ordinal);
        if ((by is not null && !NamedApprovals.Valid(by)) || (important && by is null))
        {
            return await RefuseAsync(source, "AGNI3102", "Use --clear <function> --by <name>; the name must be nonempty, at most 100 characters, and contain no control characters.", json, output, error, cancellationToken).ConfigureAwait(false);
        }

        var root = System.Text.Json.Nodes.JsonNode.Parse(text)!;
        var names = baseline.Approvals.GetValueOrDefault(function)?.ToList() ?? [];
        if (important && by is not null && !names.Contains(by.Trim(), StringComparer.Ordinal))
        {
            names.Add(by.Trim());
        }

        if (important)
        {
            root["approvals"] ??= new System.Text.Json.Nodes.JsonObject();
            root["approvals"]![function] = JsonSerializer.SerializeToNode(names);
        }

        bool cleared = !important || names.Count >= 2;
        var removed = baseline.Flags.Where(f => cleared && f.Function == function).ToArray();
        root["reReview"] = JsonSerializer.SerializeToNode(baseline.Flags.Except(removed).Select(f => new { function = f.Function, promise = f.Promise, stop = f.Stop }));
        await File.WriteAllTextAsync(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", cancellationToken).ConfigureAwait(false);
        string[] changes = [.. Importance.Cleared(baseline with { Flags = removed })];
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, cleared ? "cleared" : "waiting", ExitCodes.Success, [], [], w =>
            {
                w.WriteStartArray("changes");
                foreach (string change in changes)
                {
                    w.WriteStringValue(change);
                }

                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync((cleared ? string.Join("\n", changes.Select(c => "  " + c)) : $"Recorded {by?.Trim()} for {function}; waiting for a second different name.").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> ApproveAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        ContractSheet sheet,
        Diagnostic[] diagnostics,
        bool json,
        string? by,
        string? seen,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(source.Path);
        Baseline? old = null;
        string note = string.Empty;
        string? oldText = null;
        if (File.Exists(path))
        {
            oldText = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            (old, IReadOnlyList<string> problems) = Baseline.Read(oldText);
            if (old is null && problems.Any(p => p.Contains("quality", StringComparison.Ordinal)))
            {
                return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                    "Restore the baseline quality records before approving.", json, output, error, cancellationToken).ConfigureAwait(false);
            }

            if (old is null)
            {
                note = $"The old baseline {Path.GetFileName(path)} could not be used ({string.Join("; ", problems)}), so every promise counts as new, and any list of important functions or re-review flags in it is not carried over.";
            }
        }

        if (old?.Flags.Count > 0)
        {
            return await RefuseAsync(source, "AGNI3103", "Open re-review flags: " + string.Join(", ", old.Flags.Select(f => f.Function).Distinct(StringComparer.Ordinal)) + ". Use --clear <function> after re-reading each.", json, output, error, cancellationToken).ConfigureAwait(false);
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

        string? reviewer = by?.Trim();
        Dictionary<string, QualityRecord> quality = ApprovalLock.CurrentQuality(sheet, old);
        string? markedFunction = null;
        if (seen is not null && reviewer is not null)
        {
            markedFunction = await MarkSeenAsync(source, tree, sheet, old, quality, seen, reviewer, cancellationToken).ConfigureAwait(false);
            if (markedFunction is null)
            {
                return await RefuseAsync(source, DiagnosticCodes.ApprovalFindingsUnseen.Code,
                    $"No current open finding has id '{seen}'.", json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        if (ApprovalLock.QualityRefusal(old, quality, reviewer, function => SecondOpinion.PromiseFingerprint(new SpecSource(source.Path, source.Text), function)) is { } refusal)
        {
            if (markedFunction is not null && oldText is not null)
            {
                JsonNode pending = JsonNode.Parse(oldText)!;
                pending["quality"] ??= new JsonObject();
                pending["quality"]![markedFunction] = JsonSerializer.SerializeToNode(quality[markedFunction], QualityRecord.JsonOptions);
                await WriteBaselineAsync(path, pending, cancellationToken).ConfigureAwait(false);
                refusal.Message = $"Recorded {reviewer} as having seen {seen}. " + refusal.Message;
            }

            return await RefuseAsync(source, refusal.Code.Code, refusal.Message, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        ContractSheet approved = ApprovalLock.Accept(sheet, old);
        var approvals = NamedApprovals.Accept(approved, old, reviewer);
        foreach (string function in old?.Important ?? [])
        {
            approvals[function] = [.. approvals[function].Where(quality[function].ReviewerSawAll)];
        }
        IReadOnlyList<ReReviewFlag> flags = [];
        IReadOnlyList<string> changes = BaselineChanges.Describe(approved, old);
        string text = Json(source.Path, approved, diagnostics, old?.Important ?? []).TrimEnd('\n', '\r') + "\n";
        var root = JsonNode.Parse(text)!;
        if (quality.Count > 0)
        {
            root["quality"] = JsonSerializer.SerializeToNode(quality, QualityRecord.JsonOptions);
        }

        root["rejectedExamples"] = JsonSerializer.SerializeToNode(old?.RejectedExamples);
        root["approvals"] = JsonSerializer.SerializeToNode(approvals);
        root["reReview"] = JsonSerializer.SerializeToNode(flags.Select(f => new { function = f.Function, promise = f.Promise, stop = f.Stop }));
        await WriteBaselineAsync(path, root, cancellationToken).ConfigureAwait(false);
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

    private static async Task<string?> MarkSeenAsync(
        SingleFileCommands.SourceInput source, SyntaxTree tree, ContractSheet sheet, Baseline? old,
        Dictionary<string, QualityRecord> quality, string id, string reviewer, CancellationToken cancellationToken)
    {
        foreach ((string function, QualityRecord record) in quality)
        {
            if (record.Findings.ContainsKey(id))
            {
                quality[function] = record.MarkSeen(id, reviewer);
                return function;
            }
        }

        List<SpecFinding> findings = await SpecCommand.InspectAsync(source, tree, cancellationToken).ConfigureAwait(false);
        SpecFinding? finding = findings.Find(f => f.Id == id && f.Kind != "not-checked");
        if (finding is null || old?.Important.Contains(finding.Function, StringComparer.Ordinal) == true)
        {
            return null;
        }

        SheetFunction owner = sheet.Functions.First(f => f.Name == finding.Function);
        QualityRecord optional = quality.GetValueOrDefault(owner.Name)
            ?? new QualityRecord(QualityRecord.Fingerprint(owner), false, null, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
        quality[owner.Name] = optional.MarkSeen(id, reviewer);
        return owner.Name;
    }

    private static async Task WriteBaselineAsync(string path, JsonNode root, CancellationToken cancellationToken)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            await File.WriteAllTextAsync(temporary, text, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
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
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        ContractSheet sheet = await DeepWork.RunAsync(() => SheetBuilder.Build(tree, VerifyCommand.VerdictOf(report), VerifyCommand.BoundsOf(report), checkedFile), cancellationToken).ConfigureAwait(false);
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
        if (!ApprovalLock.BaselineMayExist(Baseline.PathFor(source.Path)))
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
