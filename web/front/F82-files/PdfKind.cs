using System.Globalization;
using System.Text;

namespace AgniWeb.Front;

internal static partial class FileKinds
{
    private static readonly HashSet<string> PdfNames = new(StringComparer.Ordinal)
    {
        "Type", "Catalog", "Pages", "Page", "Kids", "Count", "Parent", "MediaBox", "CropBox", "Rotate",
        "Resources", "Contents", "Length", "Font", "Subtype", "Type1", "BaseFont", "Helvetica",
        "Helvetica-Bold", "Times-Roman", "Courier", "Encoding", "WinAnsiEncoding", "Size", "Root",
        "Info", "Title", "Author", "Subject", "Creator", "Producer", "CreationDate", "ModDate", "ID"
    };

    private static async Task<bool> PdfAsync(Reader reader, CancellationToken cancellationToken)
    {
        string? header = await PdfLineAsync(reader, cancellationToken);
        if (header is not ("%PDF-1.0" or "%PDF-1.1" or "%PDF-1.2" or "%PDF-1.3" or "%PDF-1.4" or "%PDF-1.5" or "%PDF-1.6" or "%PDF-1.7" or "%PDF-2.0"))
        {
            return false;
        }

        Dictionary<int, long> objects = [];
        int state = 0;
        bool catalog = false;
        long start;
        while (true)
        {
            start = reader.Position;
            string? line = await PdfLineAsync(reader, cancellationToken);
            if (line is null || line.StartsWith("%%EOF", StringComparison.Ordinal))
            {
                return false;
            }

            if (line.Length == 0 || line[0] == '%')
            {
                continue;
            }

            if (state == 0)
            {
                if (line == "xref")
                {
                    break;
                }

                string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts is not [string id, "0", "obj"] || !Number(id, out int key)
                    || key == 0 || objects.Count >= 10_000 || !objects.TryAdd(key, start))
                {
                    return false;
                }

                state = 1;
                continue;
            }

            if (line == "endobj" && state == 1)
            {
                state = 0;
            }
            else if (line == "stream" && state == 1)
            {
                state = 2;
            }
            else if (line == "endstream" && state == 2)
            {
                state = 1;
            }
            else
            {
                catalog |= state == 1 && line.Contains("/Catalog", StringComparison.Ordinal);
            }
        }

        if (!catalog || await PdfLineAsync(reader, cancellationToken) is not { } section
            || section.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["0", string countText]
            || !Number(countText, out int count) || count != objects.Count + 1
            || (await PdfLineAsync(reader, cancellationToken))?.TrimEnd(' ') != "0000000000 65535 f")
        {
            return false;
        }

        for (int id = 1; id < count; id++)
        {
            if (await PdfLineAsync(reader, cancellationToken) is not { Length: >= 18 } row
                || row.TrimEnd(' ').Length != 18 || !row.AsSpan(10, 8).SequenceEqual(" 00000 n")
                || !long.TryParse(row.AsSpan(0, 10), NumberStyles.None, CultureInfo.InvariantCulture, out long offset)
                || !objects.TryGetValue(id, out long found) || offset != found)
            {
                return false;
            }
        }

        if (await PdfLineAsync(reader, cancellationToken) != "trailer"
            || await PdfLineAsync(reader, cancellationToken) is not { } trailer
            || !trailer.StartsWith("<<", StringComparison.Ordinal) || !trailer.EndsWith(">>", StringComparison.Ordinal)
            || !trailer.Contains("/Root ", StringComparison.Ordinal) || !trailer.Contains("/Size ", StringComparison.Ordinal)
            || await PdfLineAsync(reader, cancellationToken) != "startxref"
            || !long.TryParse(await PdfLineAsync(reader, cancellationToken), NumberStyles.None, CultureInfo.InvariantCulture, out long xref)
            || xref != start || await PdfLineEndAsync(reader, cancellationToken) != "%%EOF")
        {
            return false;
        }

        return true;
    }

    private static bool Number(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static async ValueTask<string?> PdfLineAsync(Reader reader, CancellationToken cancellationToken)
    {
        string? line = await PdfLineEndAsync(reader, cancellationToken);
        if (line is null)
        {
            return null;
        }

        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '#' || (line[i] == '<' && i + 1 < line.Length && char.IsAsciiLetter(line[i + 1])))
            {
                throw new BadFileException("The PDF uses escaped names or markup. Send a simple PDF without active content.");
            }

            if (line[i] != '/')
            {
                continue;
            }

            int end = i + 1;
            while (end < line.Length && !char.IsWhiteSpace(line[end]) && "()<>[]{}/%".IndexOf(line[end], StringComparison.Ordinal) < 0)
            {
                end++;
            }

            if (!PdfNames.Contains(line[(i + 1)..end]))
            {
                throw new BadFileException("The PDF has active content or uses features that cannot be checked. Send a simple PDF without active content.");
            }

            i = end - 1;
        }

        return line;
    }

    private static async ValueTask<string?> PdfLineEndAsync(Reader reader, CancellationToken cancellationToken)
    {
        StringBuilder line = new();
        while (line.Length < 4096)
        {
            ReadOnlyMemory<byte> part = await reader.PeekAsync(1, cancellationToken);
            if (part.IsEmpty)
            {
                return line.Length == 0 ? null : line.ToString();
            }

            int value = part.Span[0];
            reader.Advance(1);
            if (value is 10 or 13)
            {
                if (value == 13 && (await reader.PeekAsync(1, cancellationToken)).Span.StartsWith("\n"u8))
                {
                    reader.Advance(1);
                }

                return line.ToString();
            }

            if (value is not (9 or (>= 32 and <= 126)))
            {
                throw new BadFileException("The PDF uses binary features that cannot be checked. Send a simple PDF without active content.");
            }

            line.Append((char)value);
        }

        throw new BadFileException("The PDF has an overly long line. Send a simpler PDF.");
    }
}
