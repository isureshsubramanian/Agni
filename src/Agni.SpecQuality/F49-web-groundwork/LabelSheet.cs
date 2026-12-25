using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.SpecQuality;

public static class LabelSheet
{
    public const string Field = "touches";

    public const string ReasonsField = "touchReasons";

    public const string MarkField = "checksTouches";

    public static ContractSheet WithLabels(ContractSheet sheet, CoreProgram program, SourceFile source)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(program);
        FunctionReach reach = FunctionReach.Of(program);
        ILookup<int, CoreFunction> byName = program.Functions
            .Where(f => f.IsPublic && !f.IsPromise && !f.IsLemma && f.Library is null && program.SourceOf(f) == source)
            .ToLookup(f => program.LocalOffset(f.NameSpan.Start, f.Span));
        return sheet with
        {
            HasLabels = true,
            Functions = [.. sheet.Functions.Select(function => byName[function.NameSpan.Start].ToArray() is { Length: > 0 } same
                ? function with { Labels = Together(same.SelectMany(f => reach.PathsOf(f.Name))) }
                : function)],
        };
    }

    public static string Shown(FunctionLabels labels) =>
        labels == FunctionLabels.None ? "nothing outside the program" : string.Join(", ", FunctionLabelNames.Names(labels));

    public static void Write(Utf8JsonWriter writer, SheetLabels? labels, bool forBaseline)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (labels is null)
        {
            return;
        }

        WriteTexts(writer, Field, FunctionLabelNames.Names(labels.All));
        if (!forBaseline && labels.Paths.Count > 0)
        {
            WriteTexts(writer, ReasonsField, labels.Reasons(FunctionLabels.Everything));
        }
    }

    public static void WriteText(StringBuilder text, SheetLabels? labels, string indent)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (labels is null)
        {
            return;
        }

        text.Append(indent).Append("Touches: ").Append(Shown(labels.All)).Append('\n');
        foreach (string reason in labels.Reasons(FunctionLabels.Everything))
        {
            text.Append(indent).Append("  ").Append(reason).Append('\n');
        }
    }

    internal static void WriteMark(Utf8JsonWriter writer, ContractSheet sheet)
    {
        if (sheet.HasLabels)
        {
            writer.WriteBoolean(MarkField, true);
        }
    }

    private static SheetLabels Together(IEnumerable<LabelPath> paths) => new([.. paths.DistinctBy(static path => path.Label).OrderBy(static path => path.Label)]);

    private static void WriteTexts(Utf8JsonWriter writer, string field, IReadOnlyList<string> texts)
    {
        writer.WriteStartArray(field);
        foreach (string text in texts)
        {
            writer.WriteStringValue(text);
        }

        writer.WriteEndArray();
    }
}
