using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Agni.Diagnostics;

public sealed record SarifEntry
{
    public SarifEntry(
        string code,
        Severity severity,
        string message,
        string file,
        int line,
        int column,
        string? ruleTitle = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (!DiagnosticCodes.IsWellFormed(code))
        {
            throw new ArgumentException($"'{code}' is not a diagnostic code; codes are AGNI followed by four digits.", nameof(code));
        }

        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentOutOfRangeException(nameof(severity));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfLessThan(line, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);
        Code = code;
        Severity = severity;
        Message = message;
        File = file;
        Line = line;
        Column = column;
        RuleTitle = ruleTitle;
    }

    public string Code { get; }

    public Severity Severity { get; }

    public string Message { get; }

    public string File { get; }

    public int Line { get; }

    public int Column { get; }

    public string? RuleTitle { get; }

    public bool HasPosition { get; init; } = true;

    public static SarifEntry FromDiagnostic(Diagnostic diagnostic) => FromDiagnostic(diagnostic, null);

    public static SarifEntry FromDiagnostic(Diagnostic diagnostic, string? path)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        LinePosition start = diagnostic.Location.Start;
        return new SarifEntry(
            diagnostic.Code,
            diagnostic.Severity,
            diagnostic.Message,
            path ?? diagnostic.Location.File.Path,
            start.Line,
            start.Column)
        {
            HasPosition = diagnostic.HasPosition,
        };
    }
}

public static class SarifReport
{
    public const string SarifVersion = "2.1.0";

    public const string ToolName = "agni";

    private static readonly string DoubleSlash = new('/', 2);

    public static string SchemaUri { get; } =
        "https:" + DoubleSlash + "docs.oasis-open.org/sarif/sarif/v2.1.0/errata01/os/schemas/sarif-schema-2.1.0.json";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public static string ToJson(IEnumerable<SarifEntry> entries, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var buffer = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = indented,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n",
        };
        using (var writer = new Utf8JsonWriter(buffer, options))
        {
            Write(writer, entries);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length) + "\n";
    }

    public static string ToJson(IEnumerable<Diagnostic> diagnostics, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        return ToJson(diagnostics.Select(SarifEntry.FromDiagnostic), indented);
    }

    public static async Task WriteFileAsync(
        string reportPath,
        IEnumerable<SarifEntry> entries,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        ArgumentNullException.ThrowIfNull(entries);
        string? directory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] bytes = Utf8NoMark.GetBytes(ToJson(entries, indented: true));
        cancellationToken.ThrowIfCancellationRequested();
        await File.WriteAllBytesAsync(reportPath, bytes, CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static void Write(Utf8JsonWriter writer, IEnumerable<SarifEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(entries);
        SarifEntry[] list = [.. entries];
        writer.WriteStartObject();
        writer.WriteString("$schema", SchemaUri);
        writer.WriteString("version", SarifVersion);
        writer.WriteStartArray("runs");
        writer.WriteStartObject();
        WriteTool(writer, list);
        WriteResults(writer, list);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteTool(Utf8JsonWriter writer, IReadOnlyList<SarifEntry> entries)
    {
        var titles = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (SarifEntry entry in entries)
        {
            if (!titles.TryGetValue(entry.Code, out string? existing) || existing is null)
            {
                titles[entry.Code] = entry.RuleTitle;
            }
        }

        writer.WriteStartObject("tool");
        writer.WriteStartObject("driver");
        writer.WriteString("name", ToolName);
        writer.WriteStartArray("rules");
        foreach (string code in titles.Keys.OrderBy(static c => c, StringComparer.Ordinal))
        {
            writer.WriteStartObject();
            writer.WriteString("id", code);
            DiagnosticCodeInfo? info = DiagnosticCodes.Find(code);
            string? shortText = info?.Title ?? titles[code];
            if (!string.IsNullOrWhiteSpace(shortText))
            {
                writer.WriteStartObject("shortDescription");
                writer.WriteString("text", shortText);
                writer.WriteEndObject();
            }

            if (info is not null && !string.IsNullOrWhiteSpace(info.Explanation))
            {
                writer.WriteStartObject("fullDescription");
                writer.WriteString("text", info.Explanation);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteResults(Utf8JsonWriter writer, IReadOnlyList<SarifEntry> entries)
    {
        writer.WriteStartArray("results");
        foreach (SarifEntry entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("ruleId", entry.Code);
            writer.WriteString("level", DiagnosticText.SeverityWord(entry.Severity));
            writer.WriteStartObject("message");
            writer.WriteString("text", entry.Message);
            writer.WriteEndObject();
            writer.WriteStartArray("locations");
            writer.WriteStartObject();
            writer.WriteStartObject("physicalLocation");
            writer.WriteStartObject("artifactLocation");
            writer.WriteString("uri", ArtifactUri(entry.File));
            writer.WriteEndObject();
            if (entry.HasPosition)
            {
                writer.WriteStartObject("region");
                writer.WriteNumber("startLine", entry.Line);
                writer.WriteNumber("startColumn", entry.Column);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static string ArtifactUri(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
        {
            return string.Empty;
        }

        if (Path.IsPathFullyQualified(path))
        {
            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }

        string normalized = path.Replace('\\', '/');
        string[] parts = normalized.Split('/');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] is not ("." or ".." or ""))
            {
                parts[i] = Uri.EscapeDataString(parts[i]);
            }
        }

        return string.Join('/', parts);
    }
}
