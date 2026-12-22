using System.Text.Json;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record ReReviewFlag(string Function, string Promise, string Stop)
{
    public string? File { get; init; }
}

public static class Importance
{
    public const string ImportantProperty = "important";

    public const string ReReviewProperty = "reReview";

    public static (IReadOnlyList<string> Important, IReadOnlyList<ReReviewFlag> Flags) Read(JsonElement root, List<string> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        return (ReadImportant(root, problems), ReadFlags(root, problems));
    }

    private static List<string> ReadImportant(JsonElement root, List<string> problems)
    {
        var names = new List<string>();
        if (!root.TryGetProperty(ImportantProperty, out JsonElement list))
        {
            return names;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("its \"important\" is not a list of function names");
            return names;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            string? name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrEmpty(name))
            {
                problems.Add("an entry of \"important\" is not a function name");
                continue;
            }

            if (names.Contains(name, StringComparer.Ordinal))
            {
                problems.Add($"the function {name} is listed as important twice");
                continue;
            }

            names.Add(name);
        }

        return names;
    }

    private static List<ReReviewFlag> ReadFlags(JsonElement root, List<string> problems)
    {
        var flags = new List<ReReviewFlag>();
        if (!root.TryGetProperty(ReReviewProperty, out JsonElement list))
        {
            return flags;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add("its \"reReview\" is not a list");
            return flags;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            string? function = StringOf(item, "function");
            string? promise = StringOf(item, "promise");
            string? stop = StringOf(item, "stop");
            if (string.IsNullOrEmpty(function) || string.IsNullOrEmpty(promise) || stop is null)
            {
                problems.Add("an entry of \"reReview\" has no \"function\", \"promise\" and \"stop\"");
                continue;
            }

            flags.Add(new ReReviewFlag(function, promise, stop));
        }

        return flags;
    }

    public static IReadOnlyList<Diagnostic> Check(ContractSheet sheet, Baseline baseline, SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(file);
        var diagnostics = new List<Diagnostic>();
        string baselineName = Path.GetFileName(Baseline.PathFor(file.Path));
        foreach (string name in baseline.Important)
        {
            SheetFunction? function = sheet.Functions.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
            if (function is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ImportantFunctionUnknown.Code,
                    Severity.Error,
                    $"{baselineName} lists {name} as important, but this file has no function {name}. A person must update the list of important functions.",
                    new SourceLocation(file, new TextSpan(0, 0))) { HasPosition = false });
                continue;
            }

            int count = baseline.Approvals.TryGetValue(name, out var names) ? names.Distinct(StringComparer.Ordinal).Count() : 0;
            if (count < 2)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ImportantNeedsTwoApprovals.Code,
                    Severity.Error,
                    $"{name} is listed as important in {baselineName} and has {count} approval names. A {(count == 0 ? "first" : "second")} person approves with --approve --by <name>.",
                    new SourceLocation(file, function.NameSpan)));
            }

        }

        return diagnostics;
    }

    public static ReReviewFlag? FlagFor(string stopLine, Baseline baseline, string? module = null)
    {
        ArgumentNullException.ThrowIfNull(stopLine);
        ArgumentNullException.ThrowIfNull(baseline);
        const string Prefix = "Agni stopped the program: ";
        if (!stopLine.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string rest = stopLine[Prefix.Length..];
        foreach (BaselineFunction function in baseline.Functions)
        {
            string shown = module is null ? function.Name : module + "." + function.Name;
            foreach (BaselinePromise promise in function.Promises)
            {
                string expected = promise.Kind == "requires"
                    ? "the caller broke the promise " + promise.Text + " of " + shown + " at "
                    : shown + " broke its promise " + promise.Text + " at ";
                if (rest.StartsWith(expected, StringComparison.Ordinal) && rest.Length > expected.Length)
                {
                    return new ReReviewFlag(function.Name, promise.Text, stopLine);
                }
            }
        }

        return null;
    }

    public static string? LastStopLine(string error)
    {
        ArgumentNullException.ThrowIfNull(error);
        string[] lines = error.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            if (lines[i].StartsWith("Agni stopped the program: ", StringComparison.Ordinal))
            {
                return lines[i];
            }
        }

        return null;
    }

    public static bool IsFlagged(IReadOnlyList<ReReviewFlag> flags, ReReviewFlag flag)
    {
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(flag);
        return flags.Any(f => string.Equals(f.Function, flag.Function, StringComparison.Ordinal)
            && string.Equals(f.Promise, flag.Promise, StringComparison.Ordinal));
    }

    public static void WriteImportant(Utf8JsonWriter writer, IReadOnlyList<string> important)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(important);
        if (important.Count == 0)
        {
            return;
        }

        writer.WriteStartArray(ImportantProperty);
        foreach (string name in important)
        {
            writer.WriteStringValue(name);
        }

        writer.WriteEndArray();
    }

    public static IReadOnlyList<string> Cleared(Baseline? old)
    {
        IReadOnlyList<ReReviewFlag> flags = old?.Flags ?? [];
        return [.. flags.Select(static f => $"cleared re-review flag of {f.Function}: {f.Promise} (after: {f.Stop})")];
    }

    private static string? StringOf(JsonElement item, string property) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
