using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;

namespace Agni.Cli;

internal sealed record DiffSection(string Baseline, bool HadBaseline, IReadOnlyList<ContractChange> Changes,
    IReadOnlyDictionary<string, CallerImpact> Callers);

internal static class ContractDiffOutput
{
    public static string Text(IReadOnlyList<DiffSection> sections, SourceFile file)
    {
        var output = new StringBuilder();
        bool complete = true;
        foreach (DiffSection section in sections)
        {
            string baseline = PromisePreview.Visible(section.Baseline);
            if (section.HadBaseline)
            {
                output.Append("Compared with ").Append(baseline).Append('\n');
            }
            else
            {
                output.Append("No baseline found at ").Append(baseline).Append(". Compared with an empty contract.\n");
            }

            if (section.Changes.Count == 0)
            {
                output.Append("No contract changes.\n");
            }

            foreach (ContractChange change in section.Changes)
            {
                if (change.Before is null && change.After is null)
                {
                    output.Append(PromisePreview.Visible(change.Description)).Append('\n');
                    continue;
                }

                PromisePreview preview = PromisePreview.Create(change, file);
                complete &= preview.Complete;
                output.Append(preview.Text(Heading(change.Description)));
            }

            foreach ((string name, CallerImpact callers) in section.Callers)
            {
                complete &= callers.Complete;
                output.Append("Callers of ").Append(PromisePreview.Visible(name)).Append(" in this file\n");
                output.Append("  Direct    ").Append(Names(callers.Direct)).Append('\n');
                output.Append("  Indirect  ").Append(Names(callers.Indirect)).Append('\n');
                if (callers.Incomplete is { } reason)
                {
                    output.Append("  Caller list incomplete. ").Append(reason).Append('\n');
                }
            }

            output.Append('\n');
        }

        if (!complete)
        {
            output.Append("Some comparisons are incomplete.\n");
        }

        return output.Append("No new approval was recorded.\n").ToString();
    }

    private static string Names(string[] names) =>
        names.Length == 0 ? "none found" : string.Join(", ", names.Select(PromisePreview.Visible));

    public static void Write(Utf8JsonWriter writer, IReadOnlyList<DiffSection> sections, SourceFile file)
    {
        bool complete = true;
        writer.WriteStartArray("comparisons");
        foreach (DiffSection section in sections)
        {
            writer.WriteStartObject();
            writer.WriteString("baseline", section.Baseline);
            writer.WriteBoolean("hadBaseline", section.HadBaseline);
            writer.WriteStartArray("changes");
            foreach (ContractChange change in section.Changes)
            {
                PromisePreview preview = PromisePreview.Create(change, file);
                complete &= preview.Complete;
                writer.WriteStartObject();
                writer.WriteString("description", change.Description);
                if (change.Function is not null)
                {
                    writer.WriteString("function", change.Function);
                }

                preview.Write(writer);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("callers");
            foreach ((string name, CallerImpact callers) in section.Callers)
            {
                complete &= callers.Complete;
                writer.WriteStartObject();
                writer.WriteString("function", name);
                writer.WriteString("scope", "currentFile");
                NamesArray(writer, "direct", callers.Direct);
                NamesArray(writer, "indirect", callers.Indirect);
                writer.WriteBoolean("complete", callers.Complete);
                if (callers.Incomplete is { } reason)
                {
                    writer.WriteString("reason", reason);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteBoolean("complete", complete);
    }

    private static void NamesArray(Utf8JsonWriter writer, string property, string[] names)
    {
        writer.WriteStartArray(property);
        foreach (string name in names)
        {
            writer.WriteStringValue(name);
        }

        writer.WriteEndArray();
    }

    private static string Heading(string description)
    {
        int end = description.IndexOf(": ", StringComparison.Ordinal);
        return end < 0 ? description : description[..end];
    }
}
