using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Core;
using Agni.Diagnostics;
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
        + "and run refuse a changed, new or removed promise, type rule or refinement, a new .NET binding, more taken on trust, or a lower verdict until a "
        + "person approves the new sheet. Open re-review flags refuse --approve. After re-reading, a person uses --clear <function>; "
        + "important functions need current specification checks, a second opinion, and --by <name> from two different people. "
        + "Use --seen <finding id> with --approve --by <name> after reading a finding; several ids go separated by commas, "
        + "and --seen all marks every open finding of the file except impossible requirements, which stay open. Agents never pass --clear.";

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, bool json, bool approve, string? clear, string? by, string? seen, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(checkedProgram);
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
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

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        ContractSheet sheet = Sheet(checkedProgram, checkedProgram.EntryFile, program, report);
        if (clear is not null)
        {
            return await ClearAsync(source, sheet, clear, approve, json, by, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (approve)
        {
            return await ApproveAsync(source, checkedProgram.EntryFile.Tree, sheet, diagnostics, json, by, seen, output, error, cancellationToken).ConfigureAwait(false);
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
        string text = "{}";
        if (ApprovalLock.BaselineMayExist(path))
        {
            try
            {
                text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                    $"The baseline {Path.GetFileName(path)} could not be read ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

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
        try
        {
            await Baseline.WriteTextAtomicallyAsync(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                $"The baseline {Path.GetFileName(path)} could not be written ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
        }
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
        if (ApprovalLock.BaselineMayExist(path))
        {
            try
            {
                oldText = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                    $"The baseline {Path.GetFileName(path)} could not be read ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
            }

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
        List<(string Id, string Function)> marks = [];
        if (seen is not null && reviewer is not null)
        {
            string[] ids = SeenList.Parse(seen) ?? [];
            var finder = new SeenFinder(source, tree, old, quality, reviewer);
            List<string> unknown = [];
            if (ids is [SeenList.All])
            {
                marks.AddRange(await finder.AllOpenAsync(cancellationToken).ConfigureAwait(false));
            }
            else
            {
                foreach (string id in ids)
                {
                    if (await finder.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } function)
                    {
                        marks.Add((id, function));
                    }
                    else
                    {
                        unknown.Add(id);
                    }
                }
            }

            if (unknown.Count > 0 && ids.Length == 1)
            {
                return await RefuseAsync(source, DiagnosticCodes.ApprovalFindingsUnseen.Code,
                    $"No current open finding has id '{unknown[0]}'.", json, output, error, cancellationToken).ConfigureAwait(false);
            }

            if (unknown.Count > 0)
            {
                string named = string.Join(", ", unknown.Select(static id => "'" + id + "'"));
                return await AgniCommandLine.ReportUsageAsync(
                    [$"{DiagnosticCodes.ApprovalFindingsUnseen.Code}: no current open finding has id {named}. Nothing was recorded."],
                    json, output, error, cancellationToken).ConfigureAwait(false);
            }

            foreach ((string id, string function) in marks)
            {
                quality[function] = finder.RecordFor(sheet, function).MarkSeen(id, reviewer);
            }
        }

        if (ApprovalLock.QualityRefusal(old, quality, reviewer, function => SecondOpinion.PromiseFingerprint(new SpecSource(source.Path, source.Text), function)) is { } refusal)
        {
            if (marks.Count > 0 && oldText is not null)
            {
                JsonNode pending = JsonNode.Parse(oldText)!;
                pending["quality"] ??= new JsonObject();
                foreach (string function in marks.Select(static m => m.Function).Distinct(StringComparer.Ordinal))
                {
                    pending["quality"]![function] = JsonSerializer.SerializeToNode(quality[function], QualityRecord.JsonOptions);
                }

                try
                {
                    await WriteBaselineAsync(path, pending, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                        $"The baseline {Path.GetFileName(path)} could not be written ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
                }

                refusal.Message = $"Recorded {reviewer} as having seen {string.Join(", ", marks.Select(static m => m.Id))}. " + refusal.Message;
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
        try
        {
            await WriteBaselineAsync(path, root, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                $"The baseline {Path.GetFileName(path)} could not be written ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
        }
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

    private static async Task WriteBaselineAsync(string path, JsonNode root, CancellationToken cancellationToken)
    {
        string text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        try
        {
            await Baseline.WriteTextAtomicallyAsync(path, text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (FileWriteException.IsWriteFailure(exception))
        {
            throw FileWriteException.From(path, exception);
        }
    }

    public static ContractSheet Sheet(CheckedProgram checkedProgram, CheckedFile file, CoreProgram program, VerificationReport report)
    {
        SourceFile source = file.Tree.File;
        VerificationReport local = ProgramCommands.ForFile(program, report, source);
        int offset = program.Modules?.Positions.FirstOrDefault(module => module.File == source)?.Offset ?? 0;
        local = local with
        {
            Promises = [.. local.Promises.Select(p => p with
            {
                Promise = p.Promise with { Span = new TextSpan(p.Promise.Span.Start - offset, p.Promise.Span.Length) },
            })],
        };
        bool refines = file.Tree.Root.ChildNode(SyntaxKind.RefinesLine) is not null;
        var localContracts = local with
        {
            Promises = [.. local.Promises.Where(promise => !promise.IsTwin && (!refines
                || program.FindFunction(promise.Function)?.NameSpan.Start != promise.Promise.Span.Start + offset))],
        };
        ContractSheet sheet = SheetBuilder.Build(file.Tree, VerifyCommand.VerdictOf(localContracts), VerifyCommand.BoundsOf(localContracts), file, checkedProgram);
        return WithRefinement(WithBroken(sheet, localContracts), file, program, local) with
        {
            LibraryAssumptions = LibraryAssumption.From(LibraryCalls.From(program, source)),
        };
    }

    private static ContractSheet WithRefinement(ContractSheet sheet, CheckedFile file, CoreProgram program, VerificationReport report)
    {
        if (sheet.Refinement is null)
        {
            return sheet;
        }

        var verdicts = report.Promises.ToLookup(promise => (promise.Promise.Span, promise.Promise.Text, promise.IsTwin));
        SheetFunction Refined(SheetFunction function)
        {
            CoreFunction? core = program.FindFunction(file.ModuleName + "." + function.Name);
            CoreFunction? simple = core is null ? null : TwinPromises.SimpleOf(program, core);
            PromiseVerdict? result = simple is null ? null
                : verdicts[(function.NameSpan, "same answers as " + simple.Name, true)].FirstOrDefault();
            return function with
            {
                Twin = simple is not null
                    ? new SheetTwin(simple.Name, VerifyCommand.Word(result?.Proved == true, result?.Counterexample,
                        result?.IsBounded == true ? result.Bound : null))
                    {
                        Bound = result?.IsBounded == true ? result.Bound : null,
                        Reason = result?.Proved == true ? null : result?.Reason,
                        Broken = result?.Counterexample is { } found ? VerifyCommand.Inputs(found) : null,
                    }
                    : null,
                Promises = [.. function.Promises.Select(promise =>
                {
                    if (promise.InheritedFrom is null)
                    {
                        return promise;
                    }

                    PromiseVerdict[] matches = [.. verdicts[(function.NameSpan, promise.Text, false)]];
                    return promise with
                    {
                        Verdict = matches.Length == 1 && matches[0].Proved ? Verdict.Proved
                            : matches.Length == 1 && matches[0].IsBounded ? Verdict.Bounded : Verdict.Guarded,
                        Bound = matches.Length == 1 ? matches[0].Bound : null,
                        Broken = matches.Length == 1 && matches[0].Counterexample is { } broken ? VerifyCommand.Inputs(broken) : null,
                    };
                })],
            };
        }

        return sheet with { Functions = [.. sheet.Functions.Select(Refined)] };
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
        CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
        return await ProgramCommands.LockAsync(program, null, null, cancellationToken).ConfigureAwait(false);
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
            writer.WriteString("file", ShownPaths.Source(path));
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
