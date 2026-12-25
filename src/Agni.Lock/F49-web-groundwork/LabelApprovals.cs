using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Lock;

internal static class LabelApprovals
{
    public static void Compare(ContractSheet sheet, Baseline baseline, SourceFile file, List<Diagnostic> diagnostics)
    {
        if (!baseline.ChecksLabels)
        {
            return;
        }

        foreach ((SheetFunction function, _, FunctionLabels gained) in Changed(sheet, baseline).Where(static change => change.Gained != FunctionLabels.None))
        {
            diagnostics.Add(new Diagnostic(DiagnosticCodes.PromiseChangedSinceApproval.Code, Severity.Error,
                $"{function.Name} can now touch more than a person approved ({LabelSheet.Shown(gained)}): {string.Join("; ", function.Labels!.Reasons(gained))}. A person must approve it.",
                new SourceLocation(file, function.NameSpan)));
        }
    }

    public static void Describe(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        foreach ((SheetFunction function, FunctionLabels before, FunctionLabels gained) in Changed(sheet, old))
        {
            if (gained != FunctionLabels.None)
            {
                lines.Add($"{function.Name} now touches {LabelSheet.Shown(gained)}: {string.Join("; ", function.Labels!.Reasons(gained))}");
            }

            if ((before & ~function.Labels!.All) is var lost && lost != FunctionLabels.None)
            {
                lines.Add($"{function.Name} no longer touches {LabelSheet.Shown(lost)}");
            }
        }
    }

    public static bool Gains(SheetFunction now, BaselineFunction before, Baseline baseline) =>
        baseline.ChecksLabels && now.Labels is { } labels && (labels.All & ~(before.Labels ?? FunctionLabels.None)) != FunctionLabels.None;

    public static bool ReadMark(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(LabelSheet.MarkField, out JsonElement mark))
        {
            return false;
        }

        if (mark.ValueKind != JsonValueKind.True)
        {
            problems.Add($"its \"{LabelSheet.MarkField}\" must be true");
        }

        return true;
    }

    public static FunctionLabels? Read(JsonElement function, string name, List<string> problems)
    {
        if (!function.TryGetProperty(LabelSheet.Field, out JsonElement list))
        {
            return null;
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"the \"{LabelSheet.Field}\" of {name} is not a list");
            return null;
        }

        FunctionLabels labels = FunctionLabels.None;
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && FunctionLabelNames.Parse(item.GetString()) is { } label)
            {
                labels |= label;
            }
            else
            {
                problems.Add($"the \"{LabelSheet.Field}\" of {name} holds something other than {FunctionLabelNames.Joined(FunctionLabelNames.Names(FunctionLabels.Everything))}");
            }
        }

        return labels;
    }

    private static IEnumerable<(SheetFunction Function, FunctionLabels Before, FunctionLabels Gained)> Changed(ContractSheet sheet, Baseline? old)
    {
        var approved = (old?.Functions ?? []).ToDictionary(static f => f.Name, static f => f.Labels ?? FunctionLabels.None, StringComparer.Ordinal);
        foreach (SheetFunction function in sheet.Functions)
        {
            if (function.Labels is { } labels)
            {
                FunctionLabels before = approved.GetValueOrDefault(function.Name);
                yield return (function, before, labels.All & ~before);
            }
        }
    }
}
