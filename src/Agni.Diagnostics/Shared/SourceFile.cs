using System.Text;

namespace Agni.Diagnostics;

public sealed class SourceFile
{
    private readonly int[] _lineStarts;
    private readonly int[] _lowSurrogateOffsets;

    public SourceFile(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(text);
        Path = path;
        Text = text;
        (_lineStarts, _lowSurrogateOffsets) = IndexText(text);
    }

    public string Path { get; }

    public string? TypedPath { get; init; }

    public string Text { get; }

    public int LineCount => _lineStarts.Length;

    public TextSpan FullSpan => new(0, Text.Length);

    public bool Contains(TextSpan span) => span.End <= Text.Length;

    public TextSpan GetLineSpan(int line)
    {
        CheckLine(line);
        int start = _lineStarts[line - 1];
        int end = line < _lineStarts.Length ? _lineStarts[line] : Text.Length;
        if (end > start && Text[end - 1] == '\n')
        {
            end--;
        }

        if (end > start && Text[end - 1] == '\r')
        {
            end--;
        }

        return TextSpan.FromBounds(start, end);
    }

    public string GetLineText(int line)
    {
        TextSpan span = GetLineSpan(line);
        return Text.Substring(span.Start, span.Length);
    }

    public int GetLine(int offset)
    {
        CheckOffset(offset);
        int index = Array.BinarySearch(_lineStarts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    public LinePosition GetPosition(int offset)
    {
        int line = GetLine(offset);
        int stop = Math.Min(offset, GetLineSpan(line).End);
        int start = _lineStarts[line - 1];
        int pairs = PairsThrough(stop) - PairsThrough(start);
        return new LinePosition(line, stop - start - pairs + 1);
    }

    public int GetOffset(LinePosition position)
    {
        if (!TryGetOffset(position, out int offset))
        {
            throw new ArgumentOutOfRangeException(nameof(position), $"Position {position} is not in {Path}.");
        }

        return offset;
    }

    public bool TryGetOffset(LinePosition position, out int offset)
    {
        offset = 0;
        if (position.Line < 1 || position.Line > LineCount || position.Column < 1)
        {
            return false;
        }

        TextSpan line = GetLineSpan(position.Line);
        int i = line.Start;
        for (int column = 1; column < position.Column; column++)
        {
            if (i >= line.End)
            {
                return false;
            }

            i += RuneWidth(i);
        }

        offset = i;
        return true;
    }

    public int ColumnsOnFirstLine(TextSpan span)
    {
        int line = GetLine(span.Start);
        int end = Math.Min(span.End, GetLineSpan(line).End);
        int columns = 0;
        for (int i = span.Start; i < end; i += RuneWidth(i))
        {
            columns++;
        }

        return columns;
    }

    private int PairsThrough(int offset)
    {
        int index = Array.BinarySearch(_lowSurrogateOffsets, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    private int RuneWidth(int index) =>
        Rune.DecodeFromUtf16(Text.AsSpan(index), out _, out int consumed) == System.Buffers.OperationStatus.Done
            ? consumed
            : 1;

    private void CheckLine(int line)
    {
        if (line < 1 || line > LineCount)
        {
            throw new ArgumentOutOfRangeException(nameof(line), $"Line {line} is not in {Path}, which has {LineCount} lines.");
        }
    }

    private void CheckOffset(int offset)
    {
        if (offset < 0 || offset > Text.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), $"Offset {offset} is not in {Path}, which is {Text.Length} code units long.");
        }
    }

    private static (int[] LineStarts, int[] LowSurrogateOffsets) IndexText(string text)
    {
        var starts = new List<int> { 0 };
        var lowSurrogates = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                starts.Add(i + 1);
            }
            else if (c == '\n')
            {
                starts.Add(i + 1);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                lowSurrogates.Add(++i);
            }
        }

        return ([.. starts], [.. lowSurrogates]);
    }
}
