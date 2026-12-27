using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Lock;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class EditCommand
{
    public const string InstructionOption = "--instruction";

    public const string DryRunOption = "--dry-run";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    private static readonly string[] FieldOptions =
    [
        EditInstruction.FunctionField, EditInstruction.LoopField, EditInstruction.LineField, EditInstruction.TextField,
        EditInstruction.NameField, EditInstruction.ToField, EditInstruction.AfterField,
    ];

    public static IReadOnlyList<OptionInfo> Options { get; } =
    [
        new("--fn", "<name>", "the function or lemma to change"),
        new("--loop", "<n>", "the loop inside it, counted from 1 in the order loops start"),
        new("--line", "<n or text>", "the requires, ensures, invariant or decreases clause, by number or exact text"),
        new("--text", "<text>", "one new clause (which may span lines), body, function or lemma"),
        new("--name", "<name>", "with rename-local, the local name to rename"),
        new("--to", "<name>", "with rename-local, the new name"),
        new("--after", "<name>", "with insert-function and insert-lemma, the item to insert after"),
        new(InstructionOption, "<json>", "the whole instruction as one JSON object, in place of the instruction name and options"),
        new(DryRunOption, null, "change nothing; show the change as a diff"),
    ];

    public static string Detail
    {
        get
        {
            var text = new StringBuilder();
            text.AppendLine("Changes one .agni file by one instruction and writes it back in the standard layout. Instructions:");
            foreach ((EditKind _, string name, string[] required, string[] optional, string help) in EditInstruction.Forms)
            {
                string fields = string.Join(' ', required.Select(f => $"--{f} <{f}>").Concat(optional.Select(f => $"[--{f} <{f}>]")));
                text.AppendLine(CultureInfo.InvariantCulture, $"  {name} {fields}");
                text.AppendLine(CultureInfo.InvariantCulture, $"      {help}");
            }

            text.AppendLine("The JSON form names the instruction in \"edit\" and the rest by the same names: "
                + "--instruction '{\"edit\":\"add-line\",\"fn\":\"largest\",\"loop\":1,\"text\":\"invariant i >= 1\"}'.");
            text.Append("A refused edit leaves the file unchanged and gives 1. The approval lock applies to promises and type rules "
                + "as it does in agni check. An edit is refused if the baseline cannot be read.");
            return text.ToString();
        }
    }

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        (EditInstruction? instruction, List<string> problems) = ReadInstruction(input);
        problems.InsertRange(0, SingleFileCommands.CheckOperands("edit", [input.Operands[0]]));
        if (problems.Count > 0 || instruction is null)
        {
            return await AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string path = input.Operands[0];
        bool dryRun = input.Options.ContainsKey(DryRunOption);
        using SourceWriteLock? held = dryRun ? null : await SourceWriteLock.TakeAsync(path, cancellationToken).ConfigureAwait(false);
        byte[] bytes;
        try
        {
            bytes = held is null
                ? await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)
                : await held.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await AgniCommandLine.ReportUsageAsync([$"The file '{ShownPaths.Slashes(path)}' could not be read: {exception.Message}"], input.Json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        SingleFileCommands.SourceInput source;
        try
        {
            source = new SingleFileCommands.SourceInput(path, bytes);
        }
        catch (DecoderFallbackException)
        {
            return await AgniCommandLine.ReportUsageAsync(["The input file is not valid UTF-8."], input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        var report = new Report(input.Json, output, error, path, EditInstruction.NameOf(instruction.Kind));
        CheckedFile? original = instruction.Kind == EditKind.RenameLocal
            ? (await ProgramCommands.LoadAsync(path, source.Text, cancellationToken).ConfigureAwait(false)).EntryFile
            : null;
        SyntaxTree tree = original?.Tree
            ?? await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(path, source.Text)), cancellationToken).ConfigureAwait(false);
        EditResult result = await DeepWork.RunAsync(
            () => StructuredEdit.Apply(tree, instruction, node => original?.SymbolOf(node)?.NameSpan), cancellationToken).ConfigureAwait(false);
        if (result.Problem is { } problem)
        {
            var location = new SourceLocation(tree.File, problem.Span);
            Diagnostic refused = new(problem.Code, Severity.Error, problem.Message, location,
                [.. problem.Related.Select(r => new RelatedLocation(new SourceLocation(tree.File, r.Span), r.Label))]);
            return await report.RefusedAsync([refused], problem.Message, cancellationToken).ConfigureAwait(false);
        }

        string edited = result.Text!;
        var target = new SourceLocation(tree.File, result.Target);
        (List<Diagnostic> newErrors, int newProblems) = await ErrorsAsync(path, edited, cancellationToken).ConfigureAwait(false);
        string baseline = Baseline.PathFor(path);
        string shownBaseline = Path.GetFileName(baseline);
        if (newErrors.Count > 0 || newProblems > 0)
        {
            (List<Diagnostic> oldErrors, int oldProblems) = await ErrorsAsync(path, source.Text, cancellationToken).ConfigureAwait(false);
            bool added = newProblems > oldProblems || AddedErrors(oldErrors, newErrors);
            if (!added && result.TouchesPromise && newErrors.Count > 0 && ApprovalLock.BaselineMayExist(baseline))
            {
                string reason = $"{ShownPaths.Slashes(path)} is locked by {shownBaseline} and still has errors, so the approval lock cannot compare its promises; "
                    + $"the edit ({result.Summary}) changes a requires or ensures line and was refused. Fix the errors first.";
                return await report.RefusedAsync([new Diagnostic(StructuredEdit.LockedWhileErrorsCode, Severity.Error, reason, target)], reason, cancellationToken)
                    .ConfigureAwait(false);
            }

            string list = newErrors.Count == 0 ? "the edited program could not be compiled" : string.Join("; ", newErrors.Select(d =>
                $"{d.Code} at {Place(d, path)}: {d.Message}"));
            string effect = added ? "add" : "leave";
            string message = $"The edit ({result.Summary}) would {effect} errors that agni check would report, so it was not made: {list}";
            return await report.RefusedAsync([new Diagnostic(StructuredEdit.WouldAddErrorsCode, Severity.Error, message, target)], message, cancellationToken)
                .ConfigureAwait(false);
        }

        byte[] editedBytes = Utf8NoMark.GetBytes(edited);
        var after = new SingleFileCommands.SourceInput(path, editedBytes);
        IReadOnlyList<Diagnostic> locked = await ContractsCommand.LockAsync(after, cancellationToken).ConfigureAwait(false);
        if (locked.Count > 0)
        {
            if (locked.All(d => d.Code == DiagnosticCodes.BaselineWithoutSource.Code))
            {
                return await report.RefusedAsync([.. locked], locked[0].Message, cancellationToken, diagnosticsOnly: true).ConfigureAwait(false);
            }

            string context = Baseline.PathsFor(path).Count > 1
                ? $"would leave {ShownPaths.Slashes(path)} in conflict with its approvals"
                : result.TouchesPromise
                    ? $"touches a promise, and {shownBaseline} locks the promises of {ShownPaths.Slashes(path)}"
                    : $"would leave {ShownPaths.Slashes(path)} in conflict with {shownBaseline}";
            string reason = $"The edit ({result.Summary}) {context}, "
                + "so the approval lock refused it, as agni check would refuse the same change made by hand. "
                + "Only a person can approve a promise change, with agni contracts --approve.";
            return await report.RefusedAsync([.. locked], reason, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(edited, source.Text, StringComparison.Ordinal) && !source.HasByteOrderMark)
        {
            return await report.DoneAsync("unchanged", result.Summary, string.Empty, written: false, cancellationToken).ConfigureAwait(false);
        }

        string diff = TextDiff.Unified(path, source.HasByteOrderMark ? "\uFEFF" + source.Text : source.Text, edited);
        if (dryRun)
        {
            return await report.DoneAsync("dry-run", result.Summary, diff, written: false, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await SavedTestBodies.ReplaceLockedAsync(held!, bytes, editedBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw FileWriteException.From(path, exception);
        }

        return await report.DoneAsync("edited", result.Summary, diff, written: true, cancellationToken).ConfigureAwait(false);
    }

    internal static (EditInstruction? Instruction, List<string> Problems) ReadInstruction(CommandLineInput input)
    {
        var problems = new List<string>();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        string? name;
        if (input.Options.TryGetValue(InstructionOption, out string? json))
        {
            if (input.Operands.Count > 1)
            {
                problems.Add($"With --instruction, 'agni edit' takes only the .agni file, but '{input.Operands[1]}' came after it.");
            }

            string[] mixed = [.. FieldOptions.Where(f => input.Options.ContainsKey("--" + f)).Select(f => "--" + f)];
            if (mixed.Length > 0)
            {
                problems.Add($"--instruction holds the whole instruction, so {string.Join(", ", mixed)} cannot be given as well.");
            }

            if (input.Operands.Count > 1)
            {
                return (null, problems);
            }

            name = ReadJson(json ?? string.Empty, fields, problems);
        }
        else
        {
            if (input.Operands.Count < 2)
            {
                problems.Add("'agni edit' needs an instruction after the file, as in 'agni edit a.agni add-line --fn largest --loop 1 --text \"invariant i >= 1\"'. "
                    + "The instructions are " + string.Join(", ", EditInstruction.Forms.Select(f => f.Name)) + ".");
                return (null, problems);
            }

            if (input.Operands.Count > 2)
            {
                string extra = string.Join(' ', input.Operands.Skip(2).Select(w => $"'{w}'"));
                problems.Add($"'agni edit' takes one .agni file and one instruction name, but {extra} came after '{input.Operands[1]}'. Give text with --text, in quotes.");
            }

            name = input.Operands[1];
            foreach (string field in FieldOptions)
            {
                if (input.Options.TryGetValue("--" + field, out string? value))
                {
                    fields[field] = value ?? string.Empty;
                }
            }
        }

        if (name is null)
        {
            return (null, problems);
        }

        if (EditInstruction.Find(name) is not EditKind kind)
        {
            problems.Add($"'{name}' is not an edit instruction. The instructions are " + string.Join(", ", EditInstruction.Forms.Select(f => f.Name)) + ".");
            return (null, problems);
        }

        (EditKind _, string _, string[] required, string[] optional, string _) = EditInstruction.Forms.First(f => f.Kind == kind);
        bool inJson = json is not null;
        string Show(string field) => inJson ? $"\"{field}\"" : "--" + field;
        foreach (string field in required.Where(f => !fields.TryGetValue(f, out string? v) || string.IsNullOrWhiteSpace(v)))
        {
            problems.Add($"{name} needs {Show(field)}.");
        }

        foreach (string field in fields.Keys.Where(f => !required.Contains(f, StringComparer.Ordinal) && !optional.Contains(f, StringComparer.Ordinal)))
        {
            problems.Add($"{name} does not use {Show(field)}.");
        }

        int? loop = null;
        if (fields.TryGetValue(EditInstruction.LoopField, out string? loopText))
        {
            if (int.TryParse(loopText, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= 1)
            {
                loop = n;
            }
            else
            {
                problems.Add($"{Show(EditInstruction.LoopField)} needs a whole number from 1, counting loops in the order they start, but '{loopText}' was given.");
            }
        }

        if (problems.Count > 0)
        {
            return (null, problems);
        }

        var instruction = new EditInstruction(
            kind,
            fields.GetValueOrDefault(EditInstruction.FunctionField),
            loop,
            fields.GetValueOrDefault(EditInstruction.LineField)?.Trim(),
            fields.GetValueOrDefault(EditInstruction.TextField),
            fields.GetValueOrDefault(EditInstruction.NameField)?.Trim(),
            fields.GetValueOrDefault(EditInstruction.ToField)?.Trim(),
            fields.GetValueOrDefault(EditInstruction.AfterField)?.Trim());
        return (instruction, problems);
    }

    private static string? ReadJson(string json, Dictionary<string, string> fields, List<string> problems)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(Utf8NoMark.GetBytes(json),
                new JsonDocumentOptions { AllowDuplicateProperties = false });
            return ReadJsonObject(document.RootElement, fields, problems);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or EncoderFallbackException)
        {
            problems.Add("--instruction needs one JSON object, as in '{\"edit\":\"remove-line\",\"fn\":\"clamp\",\"line\":2}', but it could not be read: " + exception.Message);
            return null;
        }
    }

    private static string? ReadJsonObject(JsonElement root, Dictionary<string, string> fields, List<string> problems)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            problems.Add("--instruction needs one JSON object, as in '{\"edit\":\"remove-line\",\"fn\":\"clamp\",\"line\":2}'.");
            return null;
        }

        string? name = null;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            JsonElement value = property.Value;
            if (property.Name == "edit")
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    name = value.GetString();
                }
                else
                {
                    problems.Add("\"edit\" must be the instruction name as a text, such as \"add-line\".");
                }
            }
            else if (!FieldOptions.Contains(property.Name, StringComparer.Ordinal))
            {
                problems.Add($"\"{property.Name}\" is not a field of an edit instruction. The fields are \"edit\", " + string.Join(", ", FieldOptions.Select(f => $"\"{f}\"")) + ".");
            }
            else if (value.ValueKind == JsonValueKind.String)
            {
                fields[property.Name] = value.GetString() ?? string.Empty;
            }
            else if (value.ValueKind == JsonValueKind.Number && property.Name is EditInstruction.LoopField or EditInstruction.LineField
                && value.TryGetInt32(out int number) && number >= 1)
            {
                fields[property.Name] = value.GetRawText();
            }
            else
            {
                problems.Add($"\"{property.Name}\" must be a text" + (property.Name is EditInstruction.LoopField or EditInstruction.LineField ? " or a whole number." : "."));
            }
        }

        if (name is null && !problems.Any(p => p.StartsWith("\"edit\"", StringComparison.Ordinal)))
        {
            problems.Add("--instruction needs \"edit\" with the instruction name, such as \"add-line\".");
        }

        return name;
    }

    private static async Task<(List<Diagnostic> Errors, int Problems)> ErrorsAsync(string path, string text, CancellationToken cancellationToken)
    {
        CheckedProgram program = await ProgramCommands.LoadAsync(path, text, cancellationToken).ConfigureAwait(false);
        List<Diagnostic> errors = [.. program.AllDiagnostics.Where(d => d.Severity == Severity.Error)];
        if (program.HasErrors || program.EntryFile.Main is null)
        {
            return (errors, 0);
        }

        IReadOnlyList<string> problems = await DeepWork.RunAsync(
            () => CodeGenerator.CheckProgram(CoreLowering.LowerProgram(program, cancellationToken)), cancellationToken).ConfigureAwait(false);
        return (errors, problems.Count);
    }

    private static string Place(Diagnostic diagnostic, string path)
    {
        string line = diagnostic.Location.Start.Line.ToString(CultureInfo.InvariantCulture);
        return string.Equals(diagnostic.Location.File.Path, path, StringComparison.Ordinal)
            ? $"line {line} of the edited file"
            : $"line {line} of {ShownPaths.Diagnostic(diagnostic.Location.File.Path)}";
    }

    private static bool AddedErrors(IReadOnlyList<Diagnostic> before, IReadOnlyList<Diagnostic> after)
    {
        var remaining = before.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in after)
        {
            string key = Key(diagnostic);
            if (!remaining.TryGetValue(key, out int left) || left == 0)
            {
                return true;
            }

            remaining[key] = left - 1;
        }

        return false;
    }

    private static string Key(Diagnostic diagnostic) => diagnostic.Code + "\n" + diagnostic.Message;

    private sealed class Report(bool json, TextWriter output, TextWriter error, string path, string edit)
    {
        public async Task<int> RefusedAsync(Diagnostic[] diagnostics, string reason, CancellationToken cancellationToken, bool diagnosticsOnly = false)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "edit", path, "refused", ExitCodes.Failures, diagnostics, [], w =>
                {
                    w.WriteString("edit", edit);
                    w.WriteBoolean("changed", false);
                    w.WriteString("reason", reason);
                }, cancellationToken).ConfigureAwait(false);
                return ExitCodes.Failures;
            }

            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            if (!diagnosticsOnly)
            {
                string tail = diagnostics.Length == 1 && diagnostics[0].Message == reason ? "." : ": " + reason;
                await error.WriteLineAsync($"{ShownPaths.Slashes(path)} was not changed{tail}".AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            return ExitCodes.Failures;
        }

        public async Task<int> DoneAsync(string status, string summary, string diff, bool written, CancellationToken cancellationToken)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "edit", path, status, ExitCodes.Success, [], [], w =>
                {
                    w.WriteString("edit", edit);
                    w.WriteBoolean("changed", written);
                    w.WriteString("summary", summary);
                    w.WriteString("diff", diff);
                }, cancellationToken).ConfigureAwait(false);
                return ExitCodes.Success;
            }

            string message = status switch
            {
                "unchanged" => $"{ShownPaths.Slashes(path)} is unchanged: the edit ({summary}) gives the same file.",
                "dry-run" => $"Dry run: {ShownPaths.Slashes(path)} was not changed. The edit would have {summary}.",
                _ => $"Edited {ShownPaths.Slashes(path)}: {summary}.",
            };
            if (status == "dry-run")
            {
                await output.WriteAsync(diff.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }
    }
}
