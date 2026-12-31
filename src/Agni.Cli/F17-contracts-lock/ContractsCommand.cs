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
        + "The code inside the functions is not shown. With --json the sheet is written as JSON. "
        + "Use --diff to compare the current source with the saved approval, with optional --json. "
        + "The preview lists direct and indirect callers of changed promises in the current file and flags incomplete results. "
        + "It leaves approvals untouched and uses only locally restored packages. --approve writes the sheet as "
        + "name.baseline.json next to the file and lists what changed since the old baseline; it is the person's approval, so an AI "
        + "agent never runs it, and the reviewed commit stays the real approval. While that file exists, agni check, build "
        + "and run refuse a changed, new or removed promise, type rule or refinement, a new .NET binding, more taken on trust, or a lower verdict until a "
        + "person approves the new sheet. Open re-review flags refuse --approve. After re-reading, a person uses --clear <function>; "
        + "important functions need current specification checks, a second opinion, and --by <name> from two different people. "
        + "A person marks one with --important <function> and takes the mark away with --not-important <function>. "
        + "Agni saves the name and date of an approval; the name is typed and Agni does not check who typed it. "
        + "A baseline changed by hand is refused. "
        + "Use --seen <finding id> with --approve --by <name> after reading a finding; several ids go separated by commas, "
        + "and --seen all marks every open finding of the file except impossible requirements, which stay open. Agents never pass --clear. "
        + "The sheet also shows each database command in full, whether it reads or changes data, and the functions that use it; "
        + "agni build, run and test refuse a new or changed database command until a person approves it, also when no approval file exists yet.";

    public const string ImportantOption = "--important";

    public const string NotImportantOption = "--not-important";

    public static string? UsageProblem(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Options.ContainsKey("--diff") && input.Options.Count != 1)
        {
            return "Use --diff alone or with --json. Review and approval are separate operations.";
        }

        bool approves = input.Options.ContainsKey("--approve");
        bool clears = input.Options.ContainsKey("--clear");
        bool listsExamples = input.Options.ContainsKey("--examples");
        bool answersExamples = input.Options.ContainsKey("--answer");
        string? mark = input.Options.ContainsKey(ImportantOption) ? ImportantOption
            : input.Options.ContainsKey(NotImportantOption) ? NotImportantOption : null;
        if (mark is not null && input.Options.Keys.Any(option => option != mark && option != "--json"))
        {
            return $"Use {mark} <function> alone or with --json. Marking and approving are separate.";
        }

        if (approves && clears)
        {
            return "Clearing and approving are separate. Use --clear without --approve.";
        }

        if (listsExamples && answersExamples)
        {
            return "--examples and --answer cannot be used together. Run them one at a time.";
        }

        string? change = approves ? "--approve" : clears ? "--clear" : null;
        string? example = listsExamples ? "--examples" : answersExamples ? "--answer" : null;
        if (change is not null && example is not null)
        {
            return $"{change} and {example} cannot be used together. Run them one at a time: first 'agni contracts' with {example}, then with {change}.";
        }

        return change is null && input.Options.ContainsKey("--by") ? "--by needs --approve, as in 'agni contracts bank.agni --approve --by Asha'." : null;
    }

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(checkedProgram);
        ArgumentNullException.ThrowIfNull(input);
        bool json = input.Json;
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
        ContractSheet sheet = Sheet(checkedProgram, checkedProgram.EntryFile, program, report) with
        {
            MayUse = await MayUseList.OfAsync(checkedProgram, checkedProgram.EntryFile, cancellationToken).ConfigureAwait(false),
        };
        if (input.Options.ContainsKey("--diff"))
        {
            return await DiffAsync(source, checkedProgram.EntryFile, sheet, diagnostics, json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        string? by = input.Options.GetValueOrDefault("--by");
        if (input.Options.GetValueOrDefault("--clear") is { } clear)
        {
            return await ClearAsync(source, sheet, clear, json, by, output, error, cancellationToken).ConfigureAwait(false);
        }

        foreach (string option in new[] { ImportantOption, NotImportantOption })
        {
            if (input.Options.GetValueOrDefault(option) is { } function)
            {
                return await MarkAsync(source, checkedProgram.EntryFile.Tree.File, sheet, function, option == ImportantOption, json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        if (input.Options.ContainsKey("--approve"))
        {
            string? seen = input.Options.GetValueOrDefault("--seen");
            return await ApproveAsync(source, checkedProgram.EntryFile.Tree, sheet, program, diagnostics, json, by, seen, output, error, cancellationToken).ConfigureAwait(false);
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

    private static async Task<int> DiffAsync(SingleFileCommands.SourceInput source, CheckedFile entry, ContractSheet sheet,
        Diagnostic[] diagnostics, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> candidates = Baseline.PathsFor(source.Path);
        SourceFile file = entry.Tree.File;
        CallerIndex? index = null;
        var sections = new List<DiffSection>();
        int remaining = 256;
        long characters = 65536;
        foreach (string path in candidates.Where(ApprovalLock.BaselineMayExist).DefaultIfEmpty(candidates[^1]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = ApprovalLock.BaselineName(path, candidates.Count > 1);
            var (prior, text, problem) = await ApprovalLock.ReadAsync(file, path, name, cancellationToken).ConfigureAwait(false);
            problem ??= prior is null ? null : ApprovalLock.CheckLegacyText(sheet, prior, file, name);
            if (problem is not null || (prior is null && text is not null))
            {
                return await RefuseAsync(source, problem?.Code ?? DiagnosticCodes.BaselineUnreadable.Code,
                    PromisePreview.Visible(problem?.Message ?? $"The file {name} is not an Agni approval."),
                    json, output, error, cancellationToken).ConfigureAwait(false);
            }

            var current = await LibraryTextApprovals.KeepUsedElsewhereAsync(sheet, prior, source.Path, cancellationToken)
                .ConfigureAwait(false);
            var changes = BaselineChanges.Review(current, prior);
            remaining -= changes.Count;
            characters -= changes.Sum(static c => (long)c.Description.Length);
            if (remaining < 0 || characters < 0)
            {
                return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                    "Comparison incomplete. The changes exceed the preview limit of 256 entries or 65,536 characters.",
                    json, output, error, cancellationToken).ConfigureAwait(false);
            }

            var callers = new Dictionary<string, CallerImpact>(StringComparer.Ordinal);
            foreach (string function in changes.Select(change => change.Function).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                index ??= CallerIndex.Build(entry, sheet, cancellationToken);
                callers.Add(function, index.Of(function, cancellationToken));
            }

            sections.Add(new(name, prior is not null, changes, callers));
        }

        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "diff", ExitCodes.Success, diagnostics, [],
                writer => ContractDiffOutput.Write(writer, sections, file), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await output.WriteAsync(ContractDiffOutput.Text(sections, file).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> RefuseAsync(
        SingleFileCommands.SourceInput source, string code, string message, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken, SourceLocation? location = null)
    {
        var diagnostic = new Diagnostic(code, Severity.Error, message,
            location ?? new SourceLocation(new SourceFile(source.Path, source.Text), new TextSpan(0, 0)))
        {
            HasPosition = location is not null,
        };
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

    private static async Task<int> MarkAsync(
        SingleFileCommands.SourceInput source, SourceFile file, ContractSheet sheet, string function, bool important, bool json,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(source.Path);
        (Baseline? baseline, string? text, Diagnostic? problem) = await ApprovalLock
            .ReadAsync(file, path, Path.GetFileName(path), cancellationToken).ConfigureAwait(false);
        if (problem is not null)
        {
            return await RefuseAsync(source, problem.Code, problem.Message, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? refused = baseline is null or { ExamplesOnly: true } || text is null ? $"{ShownPaths.Slashes(source.Path)} has no approval yet. Approve it first, then mark its important functions."
            : important && !sheet.Functions.Any(f => f.Name == function) ? $"Unknown function {function}."
            : important == baseline.Important.Contains(function, StringComparer.Ordinal)
                ? $"{function} is {(important ? "already" : "not")} marked as important."
            : null;
        if (refused is not null)
        {
            return await RefuseAsync(source, DiagnosticCodes.ImportantFunctionUnknown.Code, refused, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        JsonNode root = JsonNode.Parse(text!)!;
        root[Importance.ImportantProperty] = JsonSerializer.SerializeToNode(important
            ? baseline!.Important.Append(function) : baseline!.Important.Where(name => name != function));
        (root["approvals"] as JsonObject)?.Remove(function);
        await WriteBaselineAsync(path, root, text, cancellationToken).ConfigureAwait(false);
        string message = important
            ? $"{function} is now important. It needs approval from two different names before the program builds."
            : $"{function} is no longer important. One approval is now enough for it.";
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, important ? "marked" : "unmarked", ExitCodes.Success, [], [], w =>
            {
                w.WriteString("function", function);
                w.WriteString("message", message);
            }, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> ClearAsync(
        SingleFileCommands.SourceInput source, ContractSheet sheet, string function, bool json, string? by,
        TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string path = Baseline.PathFor(source.Path);
        string text = "{}";
        string? readText = null;
        if (ApprovalLock.BaselineMayExist(path))
        {
            try
            {
                text = readText = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                    $"The baseline {Path.GetFileName(path)} could not be read ({exception.Message}).", json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        (Baseline? baseline, _) = Baseline.Read(text);
        string? problem = !sheet.Functions.Any(f => f.Name == function) ? $"Unknown function {function}."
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
            await Baseline.WriteTextAtomicallyAsync(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", readText, cancellationToken).ConfigureAwait(false);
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
            await output.WriteLineAsync((cleared ? string.Join("\n", changes.Select(c => "  " + c)) : $"Recorded {by?.Trim()} for {function} ({ApprovalStamp.NotChecked}); waiting for a second different name.").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> ApproveAsync(
        SingleFileCommands.SourceInput source,
        SyntaxTree tree,
        ContractSheet sheet, CoreProgram program,
        Diagnostic[] diagnostics,
        bool json,
        string? by,
        string? seen,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string> candidates = Baseline.PathsFor(source.Path);
        string[] paths = [.. candidates.Where(ApprovalLock.BaselineMayExist)];
        if (paths.Length == 0)
        {
            paths = [candidates[^1]];
        }

        var updates = new List<ApprovalUpdate>();
        foreach (string path in paths)
        {
            string name = ApprovalLock.BaselineName(path, candidates.Count > 1);
            (ApprovalUpdate? update, int code) = await PrepareApprovalAsync(
                source, tree, sheet, program, diagnostics, path, name, json, by, seen, output, error, cancellationToken).ConfigureAwait(false);
            if (update is null)
            {
                return code;
            }

            updates.Add(update);
        }

        foreach (ApprovalUpdate update in updates)
        {
            await WriteBaselineAsync(update.Path, update.Root, update.OldText, cancellationToken, approve: true).ConfigureAwait(false);
        }

        ApprovalStamp stamp = updates[0].Stamp;
        bool multiple = updates.Count > 1;
        ApprovalUpdate first = updates[0];
        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "contracts", source.Path, "approved", ExitCodes.Success, diagnostics, [], w =>
            {
                w.WriteString("baseline", first.Path);
                w.WriteBoolean("hadBaseline", first.OldText is not null);
                w.WriteNumber("assumptionCount", first.AssumptionCount);
                stamp.Write(w);
                if (multiple)
                {
                    w.WriteStartArray("baselines");
                    foreach (ApprovalUpdate update in updates)
                    {
                        w.WriteStringValue(update.Path);
                    }

                    w.WriteEndArray();
                }

                w.WriteStartArray("changes");
                foreach (ApprovalUpdate update in updates)
                {
                    foreach (string change in update.Changes)
                    {
                        w.WriteStringValue(multiple ? $"{ShownPaths.Relative(update.Path)}: {change}" : change);
                    }
                }

                w.WriteEndArray();
            }, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        var report = new StringBuilder();
        foreach (ApprovalUpdate update in updates)
        {
            string shown = candidates.Count > 1 ? ShownPaths.Relative(update.Path) : update.Path;
            report.Append(update.OldText is null ? "Approved. Wrote the first baseline " : "Approved. Wrote the baseline ").Append(shown).Append('\n');
            report.Append(stamp.Display).Append(".\n");
            if (update.Changes.Count == 0)
            {
                report.Append("Nothing changed since the old baseline.\n");
            }
            else
            {
                report.Append("Changes since the old baseline:\n");
                foreach (string change in update.Changes)
                {
                    report.Append("  ").Append(change).Append('\n');
                }
            }
        }

        report.Append(System.Globalization.CultureInfo.InvariantCulture, $"Taken on trust: {first.AssumptionCount}.");
        await output.WriteLineAsync(report.ToString().AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private sealed record ApprovalUpdate(string Path, string? OldText, JsonNode Root, IReadOnlyList<string> Changes, int AssumptionCount, ApprovalStamp Stamp);

    private static async Task<(ApprovalUpdate? Update, int Code)> PrepareApprovalAsync(
        SingleFileCommands.SourceInput source, SyntaxTree tree, ContractSheet sheet, CoreProgram program, Diagnostic[] diagnostics,
        string path, string baselineName, bool json, string? by, string? seen, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        (Baseline? old, string? oldText, Diagnostic? baselineError) =
            await ApprovalLock.ReadAsync(tree.File, path, baselineName, cancellationToken).ConfigureAwait(false);
        if (old is null && oldText is not null && baselineError is null)
        {
            return (null, await RefuseAsync(source, DiagnosticCodes.BaselineUnreadable.Code,
                $"Move {baselineName} to another name before approving. It contains data from another tool.",
                json, output, error, cancellationToken).ConfigureAwait(false));
        }

        baselineError ??= old is null ? null : ApprovalLock.CheckLegacyText(sheet, old, tree.File, baselineName);
        if (baselineError is not null)
        {
            return (null, await RefuseAsync(source, baselineError.Code, baselineError.Message, json, output, error, cancellationToken).ConfigureAwait(false));
        }

        if (old?.Flags.Count > 0)
        {
            return (null, await RefuseAsync(source, "AGNI3103", "Open re-review flags: " + string.Join(", ", old.Flags.Select(f => f.Function).Distinct(StringComparer.Ordinal)) + ". Use --clear <function> after re-reading each.", json, output, error, cancellationToken).ConfigureAwait(false));
        }

        if ((by is not null && !NamedApprovals.Valid(by)) || (old?.Important.Count > 0 && by is null))
        {
            return (null, await RefuseAsync(source, DiagnosticCodes.ApprovalNameRequired.Code,
                "Use --approve --by <name>; the name must be nonempty, at most 100 characters, and contain no control characters.",
                json, output, error, cancellationToken).ConfigureAwait(false));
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
                return (null, await RefuseAsync(source, DiagnosticCodes.ApprovalFindingsUnseen.Code,
                    $"No current open finding has id '{unknown[0]}'.", json, output, error, cancellationToken).ConfigureAwait(false));
            }

            if (unknown.Count > 0)
            {
                string named = string.Join(", ", unknown.Select(static id => "'" + id + "'"));
                return (null, await AgniCommandLine.ReportUsageAsync(
                    [$"{DiagnosticCodes.ApprovalFindingsUnseen.Code}: no current open finding has id {named}. Nothing was recorded."],
                    json, output, error, cancellationToken).ConfigureAwait(false));
            }

            foreach ((string id, string function) in marks)
            {
                quality[function] = finder.RecordFor(sheet, function).MarkSeen(id, reviewer);
            }
        }

        if (ApprovalLock.QualityRefusal(old, quality, reviewer, function => SecondOpinion.PromiseFingerprint(new SpecSource(source.Path, source.Text), function)) is { } refusal)
        {
            if (refusal.Code == DiagnosticCodes.ApprovalFindingsUnseen && marks.Count > 0 && oldText is not null)
            {
                JsonNode pending = JsonNode.Parse(oldText)!;
                pending["quality"] ??= new JsonObject();
                foreach (string function in marks.Select(static m => m.Function).Distinct(StringComparer.Ordinal))
                {
                    pending["quality"]![function] = JsonSerializer.SerializeToNode(quality[function], QualityRecord.JsonOptions);
                }

                await WriteBaselineAsync(path, pending, oldText, cancellationToken).ConfigureAwait(false);

                refusal.Message = $"Recorded {reviewer} as having seen {string.Join(", ", marks.Select(static m => m.Id))}. " + refusal.Message;
            }

            SheetFunction? functionWithRefusal = sheet.Functions.FirstOrDefault(f => f.Name == refusal.Function);
            SourceLocation? location = functionWithRefusal is { Promises.Count: > 0 }
                ? new SourceLocation(tree.File, functionWithRefusal.Promises[0].Span)
                : null;
            return (null, await RefuseAsync(source, refusal.Code.Code, refusal.Message, json, output, error, cancellationToken, location).ConfigureAwait(false));
        }

        ContractSheet approved = await LibraryTextApprovals.KeepUsedElsewhereAsync(ApprovalLock.Accept(sheet, old), old, source.Path, cancellationToken).ConfigureAwait(false);
        var approvals = NamedApprovals.Accept(approved, old, reviewer);
        foreach (string function in old?.Important ?? [])
        {
            approvals[function] = [.. approvals[function].Where(quality[function].ReviewerSawAll)];
        }
        IReadOnlyList<ReReviewFlag> flags = [];
        List<string> changes = [.. BaselineChanges.Describe(approved, old)];
        string text = Json(source.Path, approved, diagnostics, old?.Important ?? [], forBaseline: true).TrimEnd('\n', '\r') + "\n";
        var root = JsonNode.Parse(text)!;
        if (quality.Count > 0)
        {
            root["quality"] = JsonSerializer.SerializeToNode(quality, QualityRecord.JsonOptions);
        }

        root["rejectedExamples"] = await RemainingRejectionsAsync(old, program, changes, cancellationToken).ConfigureAwait(false);
        Dictionary<string, string> approvedExamples = await ReviewApprovedExamplesAsync(tree, old, program, changes, cancellationToken)
            .ConfigureAwait(false);

        root["approvedExamples"] = JsonSerializer.SerializeToNode(approvedExamples);
        root["approvals"] = JsonSerializer.SerializeToNode(approvals);
        root["reReview"] = JsonSerializer.SerializeToNode(flags.Select(f => new { function = f.Function, promise = f.Promise, stop = f.Stop }));
        ApprovalStamp stamp = ApprovalStamp.Now(reviewer);
        root[ApprovalStamp.Field] = stamp.ToJson();
        return (new ApprovalUpdate(path, oldText, root, changes, approved.AssumptionCount, stamp), ExitCodes.Success);
    }

    private static async Task<Dictionary<string, string>> ReviewApprovedExamplesAsync(
        SyntaxTree tree, Baseline? baseline, CoreProgram program, List<string> changes, CancellationToken cancellationToken)
    {
        Dictionary<string, string> tests = ApprovalLock.ExampleTestContracts(tree);
        var current = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string previous) in baseline?.ApprovedExamples.AsEnumerable() ?? [])
        {
            if (!tests.TryGetValue(name, out string? body))
            {
                changes.Add($"removed approved example '{name}': was '{previous}', now removed");
            }
            else
            {
                current.Add(name, body);
                if (body != previous)
                {
                    changes.Add($"changed approved example '{name}': was '{previous}', now '{body}'");
                }
            }
        }

        foreach (var test in SavedTestBodies.ApprovedTests(tree))
        {
            if (current.TryAdd(test.Name, test.Contract) && baseline is not null)
            {
                changes.Add($"added approved example '{test.Name}': '{test.Contract}'");
            }
        }

        foreach ((string name, string body) in current)
        {
            if (baseline?.ApprovedExamples.GetValueOrDefault(name) is { } previous && body != previous)
            {
                continue;
            }

            if (await ExampleCases.FailedSavedResultAsync(program, name, cancellationToken).ConfigureAwait(false) is { } result)
            {
                changes.Add($"approved example '{name}' no longer holds: {result}");
            }
        }

        return current;
    }

    private static async Task<JsonArray> RemainingRejectionsAsync(
        Baseline? baseline, CoreProgram program, List<string> changes, CancellationToken cancellationToken)
    {
        var remaining = new JsonArray();
        if (baseline?.RejectedExamples is not { ValueKind: JsonValueKind.Array } rejected)
        {
            return remaining;
        }

        foreach (JsonElement example in rejected.EnumerateArray())
        {
            if (example.TryGetProperty("inputs", out JsonElement inputs) && inputs.ValueKind == JsonValueKind.Array
                && example.TryGetProperty("result", out JsonElement result) && result.ValueKind == JsonValueKind.String)
            {
                string?[] values = [.. inputs.EnumerateArray().Select(static input =>
                    input.ValueKind == JsonValueKind.Object && input.TryGetProperty("text", out JsonElement text)
                    && text.ValueKind == JsonValueKind.String ? text.GetString() : null)];
                if (values.All(static value => value is not null)
                    && await ExampleCases.RejectionResolvedAsync(program, example.GetProperty("function").GetString()!,
                        [.. values.Select(static value => value!)], result.GetString()!, cancellationToken).ConfigureAwait(false) is { } reason)
                {
                    changes.Add($"removed rejected example '{example.GetProperty("reading").GetString()}': {reason}");
                    continue;
                }
            }

            remaining.Add(JsonNode.Parse(example.GetRawText()));
        }

        return remaining;
    }

    private static async Task WriteBaselineAsync(string path, JsonNode root, string? readText, CancellationToken cancellationToken, bool approve = false)
    {
        string text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        try
        {
            await Baseline.WriteTextAtomicallyAsync(path, text, readText, cancellationToken, approve).ConfigureAwait(false);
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
        return WithInherited(WithRefinement(WithBroken(sheet, localContracts), file, program, local), program, local, offset) with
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

                    return WithVerdict(promise, [.. verdicts[(function.NameSpan, promise.Text, false)]]);
                })],
            };
        }

        return sheet with { Functions = [.. sheet.Functions.Select(Refined)] };
    }

    private static SheetPromise WithVerdict(SheetPromise promise, PromiseVerdict[] matches) => promise with
    {
        Verdict = matches.Length == 1 && matches[0].Proved ? Verdict.Proved
            : matches.Length == 1 && matches[0].IsBounded ? Verdict.Bounded : Verdict.Guarded,
        Bound = matches.Length == 1 ? matches[0].Bound : null,
        Broken = matches.Length == 1 && matches[0].Counterexample is { } broken ? VerifyCommand.Inputs(broken) : null,
    };

    private static ContractSheet WithInherited(ContractSheet sheet, CoreProgram program, VerificationReport report, int offset)
    {
        if (sheet.Functions.All(static function => function.ProviderPromises.Count == 0))
        {
            return sheet;
        }

        var verdicts = report.Promises.Where(static promise => !promise.IsTwin)
            .ToLookup(promise => (program.FindFunction(promise.Function)?.NameSpan.Start - offset, promise.Promise.Text));
        return sheet with
        {
            Functions = [.. sheet.Functions.Select(function =>
            {
                SheetPromise[] inherited = [.. function.ProviderPromises.Select(promise =>
                    WithVerdict(promise, [.. verdicts[(function.NameSpan.Start, promise.Text)]]))];
                return function with { InheritedPromises = inherited, ProviderPromises = inherited };
            })],
        };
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

    private static string Json(string path, ContractSheet sheet, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string>? important = null, bool forBaseline = false)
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
            SheetOutput.Write(writer, sheet, forBaseline);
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
