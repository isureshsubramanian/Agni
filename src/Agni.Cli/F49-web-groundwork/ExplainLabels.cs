using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class ExplainLabels
{
    public static IReadOnlyList<ExplainedLabels> Of(IEnumerable<(CoreProgram Program, string Id)> subjects)
    {
        var found = new List<ExplainedLabels>();
        foreach ((CoreProgram program, string id) in subjects)
        {
            CoreFunction? function = program.Functions.FirstOrDefault(f => f.IsPublic && f.Library is null && VerifyCommand.StableId(program, f.Name) == id);
            if (function is not null && !found.Any(known => known.Function == id))
            {
                found.Add(new ExplainedLabels(id, new SheetLabels(FunctionReach.Of(program).PathsOf(function.Name))));
            }
        }

        return found;
    }

    public static void Write(Utf8JsonWriter writer, IReadOnlyList<ExplainedLabels> functions)
    {
        writer.WriteStartArray("functions");
        foreach (ExplainedLabels function in functions)
        {
            writer.WriteStartObject();
            writer.WriteString("name", function.Function);
            LabelSheet.Write(writer, function.Labels, forBaseline: false);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static string Text(IReadOnlyList<ExplainedLabels> functions)
    {
        var text = new StringBuilder();
        foreach (ExplainedLabels function in functions)
        {
            text.Append('\n').Append(function.Function).Append('\n');
            LabelSheet.WriteText(text, function.Labels, "  ");
            text.Length--;
        }

        return text.ToString();
    }
}
