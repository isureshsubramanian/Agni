using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record PreviewToken(string Kind, TextSpan Span, bool Changed);

internal sealed record PreviewLine(string Text, string Verdict, IReadOnlyList<PreviewToken> Tokens);

internal sealed record PromisePreview(PreviewLine? Before, PreviewLine? After, LinePosition? Position, bool Complete)
{
    private const int MaxLineLength = 4096;

    public static PromisePreview Create(ContractChange change, SourceFile file)
    {
        var old = change.Before;
        var current = change.After;
        LinePosition? position = current is null || !file.Contains(current.Span) ? null : file.GetPosition(current.Span.Start);
        if (old?.Text.Length > MaxLineLength || current?.Text.Length > MaxLineLength)
        {
            return new(null, null, position, false);
        }

        LexedFile left = Scan(old?.Text);
        LexedFile right = Scan(current?.Text);
        int leftCount = left.Tokens.Count - 1;
        int rightCount = right.Tokens.Count - 1;
        int shorter = Math.Min(leftCount, rightCount);
        int prefix = 0;
        while (prefix < shorter && Same(prefix, prefix))
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < shorter - prefix && Same(leftCount - 1 - suffix, rightCount - 1 - suffix))
        {
            suffix++;
        }

        return new(
            old is null ? null : Line(left, BoundedVerdicts.Name(old.Verdict, old.Bound)),
            current is null ? null : Line(right, current.Broken is null ? BoundedVerdicts.Name(current.Verdict, current.Bound) : "Broken"),
            position, true);

        bool Same(int a, int b) => left.Tokens[a].Kind == right.Tokens[b].Kind
            && left.SpanOf(left.Tokens[a]).SequenceEqual(right.SpanOf(right.Tokens[b]));

        PreviewLine Line(LexedFile source, string verdict)
        {
            int count = source.Tokens.Count - 1;
            var spans = new PreviewToken[count];
            for (int i = 0; i < count; i++)
            {
                Token token = source.Tokens[i];
                spans[i] = new(token.Kind.ToString(), token.Span, i >= prefix && i < count - suffix);
            }

            return new(source.File.Text, verdict, spans);
        }
    }

    private static LexedFile Scan(string? text) => Lexer.LexWithoutStatementEnds(new SourceFile(string.Empty, text ?? string.Empty));

    public string Text(string function)
    {
        var output = new StringBuilder(Visible(function));
        if (Position is { } at)
        {
            output.Append("  ").Append(at);
        }

        output.Append('\n');
        if (!Complete)
        {
            return output.Append("  Comparison incomplete. A promise is too long to display.\n").ToString();
        }

        Show(Before, '-');
        Show(After, '+');
        return output.ToString();

        void Show(PreviewLine? line, char sign)
        {
            if (line is null)
            {
                return;
            }

            output.Append("  ").Append(sign).Append(' ').Append(Visible(line.Text))
                .Append("  (").Append(line.Verdict).Append(")\n");
            if (Before is null || After is null || line.Tokens.FirstOrDefault(t => t.Changed) is not { } first)
            {
                return;
            }

            int end = line.Tokens.Last(t => t.Changed).Span.End;
            string prefix = Visible(line.Text[..first.Span.Start]);
            string change = Visible(line.Text[first.Span.Start..end]);
            output.Append(' ', 4 + prefix.EnumerateRunes().Count()).Append('^', change.EnumerateRunes().Count()).Append('\n');
        }
    }

    public void Write(Utf8JsonWriter writer)
    {
        writer.WriteBoolean("complete", Complete);
        if (Position is { } at)
        {
            writer.WriteNumber("line", at.Line);
            writer.WriteNumber("column", at.Column);
        }

        Side("before", Before);
        Side("after", After);

        void Side(string name, PreviewLine? line)
        {
            if (line is null)
            {
                writer.WriteNull(name);
                return;
            }

            writer.WriteStartObject(name);
            writer.WriteString("text", line.Text);
            writer.WriteString("verdict", line.Verdict);
            writer.WriteStartArray("tokens");
            foreach (PreviewToken token in line.Tokens)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", token.Kind);
                writer.WriteNumber("startUtf16", token.Span.Start);
                writer.WriteNumber("lengthUtf16", token.Span.Length);
                writer.WriteBoolean("changed", token.Changed);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }
    }

    public static string Visible(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                result.Append(CultureInfo.InvariantCulture, $"\\u{{{rune.Value:X4}}}");
            }
            else
            {
                result.Append(rune);
            }
        }

        return result.ToString();
    }
}
