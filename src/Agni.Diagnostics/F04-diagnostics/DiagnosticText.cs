using System.Globalization;
using System.Text;

namespace Agni.Diagnostics;

public static class DiagnosticText
{
    public static string SeverityWord(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Note => "note",
        _ => throw new ArgumentOutOfRangeException(nameof(severity)),
    };

    public static string Format(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var text = new StringBuilder();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            Append(text, diagnostic);
            text.Append('\n');
        }

        return text.ToString();
    }

    public static string Format(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var text = new StringBuilder();
        Append(text, diagnostic);
        return text.ToString();
    }

    private static void Append(StringBuilder text, Diagnostic diagnostic)
    {
        SourceLocation location = diagnostic.Location;
        text.Append(diagnostic.HasPosition ? Where(location) : ShownPaths.Source(location.File.Path))
            .Append(": ")
            .Append(SeverityWord(diagnostic.Severity))
            .Append(' ')
            .Append(diagnostic.Code)
            .Append(": ")
            .Append(diagnostic.Message)
            .Append('\n');
        if (diagnostic.HasPosition)
        {
            AppendSnippet(text, location);
        }

        foreach (RelatedLocation related in diagnostic.Related)
        {
            text.Append("  see ").Append(Where(related.Location)).Append(": ").Append(related.Label).Append('\n');
            AppendSnippet(text, related.Location);
        }

        foreach (SuggestedFix fix in diagnostic.Fixes)
        {
            text.Append(fix.IsMachineSafe ? "  fix (machine-safe): " : "  fix (check before applying): ")
                .Append(fix.Title)
                .Append('\n');
            foreach (TextEdit edit in fix.Edits)
            {
                text.Append("    ").Append(DescribeEdit(edit, location.File)).Append('\n');
            }
        }
    }

    private static string Where(SourceLocation location)
    {
        LinePosition start = location.Start;
        return string.Create(CultureInfo.InvariantCulture, $"{ShownPaths.Source(location.File.Path)}:{start.Line}:{start.Column}");
    }

    private static void AppendSnippet(StringBuilder text, SourceLocation location)
    {
        SourceFile file = location.File;
        int line = file.GetLine(location.Span.Start);
        string lineText = file.GetLineText(line);
        string number = line.ToString(CultureInfo.InvariantCulture);
        string gutter = new(' ', number.Length);

        text.Append("  ").Append(number).Append(" | ").Append(lineText).Append('\n');

        int lineStart = file.GetLineSpan(line).Start;
        var pad = new StringBuilder();
        foreach (Rune rune in file.Text.AsSpan(lineStart, location.Span.Start - lineStart).EnumerateRunes())
        {
            pad.Append(rune.Value == '\t' ? '\t' : ' ');
        }

        int width = Math.Max(1, file.ColumnsOnFirstLine(location.Span));
        text.Append("  ").Append(gutter).Append(" | ").Append(pad).Append('^', width).Append('\n');
    }

    private static string DescribeEdit(TextEdit edit, SourceFile primary)
    {
        SourceLocation location = edit.Location;
        string inFile = ReferenceEquals(location.File, primary)
            || string.Equals(location.File.Path, primary.Path, StringComparison.Ordinal)
            ? string.Empty
            : " in " + ShownPaths.Source(location.File.Path);
        LinePosition start = location.Start;
        LinePosition end = location.End;
        string from = string.Create(CultureInfo.InvariantCulture, $"line {start.Line}, column {start.Column}");
        string to = string.Create(CultureInfo.InvariantCulture, $"line {end.Line}, column {end.Column}");
        string old = Quote(location.File.Text.Substring(location.Span.Start, location.Span.Length));

        if (location.Span.IsEmpty)
        {
            return $"insert {Quote(edit.Replacement)} at {from}{inFile}";
        }

        return edit.Replacement.Length == 0
            ? $"delete {old} from {from} to {to}{inFile}"
            : $"replace {old} from {from} to {to}{inFile} with {Quote(edit.Replacement)}";
    }

    private static string Quote(string value)
    {
        var quoted = new StringBuilder(value.Length + 2).Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                case '"': quoted.Append("\\\""); break;
                case '\\': quoted.Append("\\\\"); break;
                default: quoted.Append(c); break;
            }
        }

        return quoted.Append('"').ToString();
    }
}
