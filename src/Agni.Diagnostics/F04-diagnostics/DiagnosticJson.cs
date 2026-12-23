using System.Text;
using System.Text.Json;

namespace Agni.Diagnostics;

public static class DiagnosticJson
{
    public const int FormatVersion = 1;

    public static string ToJson(IEnumerable<Diagnostic> diagnostics, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = indented }))
        {
            Write(writer, diagnostics);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public static void Write(Utf8JsonWriter writer, IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(diagnostics);
        writer.WriteStartObject();
        writer.WriteNumber("formatVersion", FormatVersion);
        writer.WriteStartArray("diagnostics");
        foreach (Diagnostic diagnostic in diagnostics)
        {
            WriteDiagnostic(writer, diagnostic);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WriteDiagnostic(Utf8JsonWriter writer, Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(diagnostic);
        writer.WriteStartObject();
        writer.WriteString("code", diagnostic.Code);
        writer.WriteString("severity", DiagnosticText.SeverityWord(diagnostic.Severity));
        writer.WriteString("message", diagnostic.Message);
        if (diagnostic.HasPosition)
        {
            WriteLocation(writer, diagnostic.Location);
        }
        else
        {
            writer.WriteString("file", ShownPaths.Source(diagnostic.Location.File.Path));
        }

        writer.WriteStartArray("related");
        foreach (RelatedLocation related in diagnostic.Related)
        {
            writer.WriteStartObject();
            writer.WriteString("label", related.Label);
            WriteLocation(writer, related.Location);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("fixes");
        foreach (SuggestedFix fix in diagnostic.Fixes)
        {
            writer.WriteStartObject();
            writer.WriteString("title", fix.Title);
            writer.WriteBoolean("machineSafe", fix.IsMachineSafe);
            writer.WriteStartArray("edits");
            foreach (TextEdit edit in fix.Edits)
            {
                writer.WriteStartObject();
                WriteLocation(writer, edit.Location);
                writer.WriteString("replacement", edit.Replacement);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteLocation(Utf8JsonWriter writer, SourceLocation location)
    {
        writer.WriteString("file", ShownPaths.Source(location.File.Path));
        WritePosition(writer, "start", location.Start);
        WritePosition(writer, "end", location.End);
        writer.WriteNumber("offset", location.Span.Start);
        writer.WriteNumber("length", location.Span.Length);
    }

    private static void WritePosition(Utf8JsonWriter writer, string name, LinePosition position)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("line", position.Line);
        writer.WriteNumber("column", position.Column);
        writer.WriteEndObject();
    }
}
