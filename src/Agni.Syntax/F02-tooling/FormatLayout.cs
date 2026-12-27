using System.Text;
using Agni.Diagnostics;

namespace Agni.Syntax;

internal sealed class FormatLayout
{
    private const int IndentWidth = 4;

    private enum FrameKind
    {
        Exploded,
        Inline,
        Multi,
        Plain,
    }

    private enum LineStart
    {
        Join,
        TopLevel,
        Statement,
        Level,
        Promise,
        Closer,
        Continuation,
        EndOfFile,
    }

    private sealed class Frame(FrameKind kind)
    {
        public FrameKind Kind { get; } = kind;

        public bool ExpectItem { get; set; } = kind == FrameKind.Multi;

        public bool HasItems { get; set; }
    }

    private sealed record Gap(string? EndOfLineComment, List<string?> Lines, bool HasBreak);

    private readonly string _text;
    private readonly string _newline;
    private readonly StringBuilder _out = new();
    private readonly List<Frame> _frames = [];
    private int _level;
    private FormatItem? _previous;
    private int _gapStart;
    private Gap? _beforeDropped;

    private bool _droppedComma;
    private bool _lastWasComma;
    private bool _previousTopLevelWasUse;

    private FormatLayout(string text)
    {
        _text = text;
        int crlf = 0;
        int lf = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > 0 && text[i - 1] == '\r')
                {
                    crlf++;
                }
                else
                {
                    lf++;
                }
            }
        }

        _newline = crlf > lf ? "\r\n" : "\n";
    }

    public static string Run(string text, IReadOnlyList<FormatItem> items)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(items);
        var layout = new FormatLayout(text);
        foreach (FormatItem item in items)
        {
            layout.Place(item);
        }

        string result = layout._out.ToString().TrimEnd('\r', '\n', ' ');
        return result.Length == 0 ? string.Empty : result + layout._newline;
    }

    private Frame? Top => _frames.Count > 0 ? _frames[^1] : null;

    private static bool ContinuesAfter(FormatItem item) =>
        !item.IsVerbatim
        && (TokenFacts.ContinuesLineAfter(item.Kind) || item.Has(ItemFlags.JoinsTwoValues))
        && item.Kind is not (TokenKind.OpenBrace or TokenKind.OpenParen or TokenKind.OpenBracket);

    internal static bool NoSpaceBetween(FormatItem previous, FormatItem next)
    {
        if (previous.Has(ItemFlags.NoSpaceAfter) || next.Has(ItemFlags.NoSpaceBefore))
        {
            return true;
        }

        if (!previous.IsVerbatim
            && previous.Kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.Dot or TokenKind.DotDot or TokenKind.TextStart or TokenKind.TextMiddle)
        {
            return true;
        }

        if (!next.IsVerbatim
            && next.Kind is TokenKind.Comma or TokenKind.Colon or TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.Dot
                or TokenKind.DotDot or TokenKind.Question or TokenKind.TextMiddle or TokenKind.TextEnd)
        {
            return true;
        }

        return (previous.Role == ItemRole.ExplodedOpen && next.Role == ItemRole.ExplodedClose)
            || (previous.Role == ItemRole.InlineOpen && next.Role == ItemRole.InlineClose);
    }

    private static bool HasComment(Gap gap) => gap.EndOfLineComment is not null || gap.Lines.Exists(static line => line is not null);

    private static Gap Join(Gap before, Gap after)
    {
        int last = before.Lines.FindLastIndex(static line => line is not null);
        List<string?> lines = [.. before.Lines.Take(last + 1)];
        if (after.EndOfLineComment is not null)
        {
            lines.Add(after.EndOfLineComment);
        }

        lines.AddRange(after.Lines);
        return new Gap(before.EndOfLineComment, lines, HasBreak: true);
    }

    private void Place(FormatItem item)
    {
        Gap gap = ReadGap(_gapStart, item.Start, _previous is not null);
        if (_beforeDropped is not null)
        {
            gap = Join(_beforeDropped, gap);
            _beforeDropped = null;
        }

        if (_droppedComma && item.Kind == TokenKind.Greater && HasComment(gap))
        {
            _out.Append(',');
        }

        _droppedComma = item.Has(ItemFlags.DropComma);

        if (item.Has(ItemFlags.DropComma))
        {
            _beforeDropped = HasComment(gap) ? gap : null;
            _gapStart = item.End;
            return;
        }

        bool isEnd = item.Kind == TokenKind.EndOfFile;
        bool forced = HasComment(gap);
        Frame? multi = Top is { Kind: FrameKind.Multi } m ? m : null;
        bool itemStart = multi is { ExpectItem: true } && item.Role != ItemRole.MultiClose;
        if (item.Role == ItemRole.MultiClose && multi is { HasItems: true } && !_lastWasComma)
        {
            _out.Append(',');
        }

        int innerLevel = _level;
        if (item.IsCloser && _frames.Count > 0)
        {
            Frame closed = _frames[^1];
            _frames.RemoveAt(_frames.Count - 1);
            if (closed.Kind is FrameKind.Exploded or FrameKind.Multi)
            {
                _level--;
            }
        }

        bool emptyBlock = item.Role == ItemRole.ExplodedClose && _previous?.Role == ItemRole.ExplodedOpen && !forced;
        LineStart start = Classify(item, gap, forced, itemStart, emptyBlock, isEnd);
        if (start == LineStart.Join)
        {
            if (!isEnd && _previous is not null && !NoSpaceBetween(_previous, item))
            {
                _out.Append(' ');
            }
        }
        else
        {
            BreakLine(item, gap, start, innerLevel);
        }

        if (!isEnd)
        {
            string text = _text.Substring(item.Start, item.End - item.Start);
            _out.Append(item.IsVerbatim ? Normalized(text) : text);
        }

        Update(item, multi, itemStart);
        _gapStart = item.End;
    }

    private LineStart Classify(FormatItem item, Gap gap, bool forced, bool itemStart, bool emptyBlock, bool isEnd)
    {
        if (isEnd)
        {
            return forced ? LineStart.EndOfFile : LineStart.Join;
        }

        if (item.Has(ItemFlags.TopLevelStart))
        {
            return LineStart.TopLevel;
        }

        if (item.Has(ItemFlags.StatementStart))
        {
            return LineStart.Statement;
        }

        if (item.Has(ItemFlags.PromiseStart))
        {
            return LineStart.Promise;
        }

        if (item.Has(ItemFlags.OwnLine))
        {
            return LineStart.Level;
        }

        if (item.Role == ItemRole.ExplodedClose)
        {
            return emptyBlock ? LineStart.Join : LineStart.Closer;
        }

        if (item.Role == ItemRole.MultiClose)
        {
            return LineStart.Closer;
        }

        if (itemStart)
        {
            return LineStart.Level;
        }

        if (forced)
        {
            return item.Kind == TokenKind.ElseKeyword ? LineStart.Level : LineStart.Continuation;
        }

        bool preserved = gap.HasBreak
            && _previous is not null
            && (item.Kind == TokenKind.Dot || ContinuesAfter(_previous));
        return preserved ? LineStart.Continuation : LineStart.Join;
    }

    private void BreakLine(FormatItem item, Gap gap, LineStart start, int innerLevel)
    {
        if (_previous is not null)
        {
            if (gap.EndOfLineComment is not null)
            {
                _out.Append(' ').Append(gap.EndOfLineComment);
            }

            _out.Append(_newline);
        }

        int indent = start switch
        {
            LineStart.Continuation => _level + Math.Max(1, item.PromiseDepth),
            LineStart.EndOfFile => 0,
            _ => _level + item.PromiseDepth,
        };
        int commentIndent = start switch
        {
            LineStart.Closer => innerLevel + item.PromiseDepth,
            LineStart.Level when item.Has(ItemFlags.OwnLine) => indent + 1,
            _ => indent,
        };
        int leading = 0;
        while (leading < gap.Lines.Count && gap.Lines[leading] is null)
        {
            leading++;
        }

        bool allowInner = start is LineStart.TopLevel or LineStart.Statement or LineStart.Closer or LineStart.EndOfFile;
        bool allowTrailing = start is LineStart.TopLevel or LineStart.Statement;
        int wanted = LeadingBlankLines(item, start, leading, leading < gap.Lines.Count);
        for (int i = 0; i < wanted; i++)
        {
            _out.Append(_newline);
        }

        bool blankPending = false;
        bool wroteComment = false;
        for (int i = leading; i < gap.Lines.Count; i++)
        {
            string? line = gap.Lines[i];
            if (line is null)
            {
                blankPending = true;
                continue;
            }

            if (blankPending && allowInner)
            {
                _out.Append(_newline);
            }

            blankPending = false;
            AppendIndent(commentIndent);
            _out.Append(line).Append(_newline);
            wroteComment = true;
        }

        if (blankPending && allowTrailing && wroteComment)
        {
            _out.Append(_newline);
        }

        if (start != LineStart.EndOfFile)
        {
            AppendIndent(indent);
        }
    }

    private int LeadingBlankLines(FormatItem item, LineStart start, int sourceBlankLines, bool hasComments)
    {
        if (_previous is null)
        {
            return 0;
        }

        switch (start)
        {
            case LineStart.TopLevel:
                return item.Has(ItemFlags.UseLine) && _previousTopLevelWasUse ? 0 : 1;
            case LineStart.Closer when !hasComments:
                return 0;
            case LineStart.Statement when item.Has(ItemFlags.BlankLineBefore):
                return 1;
            case LineStart.Statement:
            case LineStart.Closer when item.Role == ItemRole.ExplodedClose:
                return _previous.Role == ItemRole.ExplodedOpen ? 0 : Math.Min(sourceBlankLines, 1);
            case LineStart.EndOfFile:
                return Math.Min(sourceBlankLines, 1);
            default:
                return 0;
        }
    }

    private void Update(FormatItem item, Frame? multi, bool itemStart)
    {
        if (itemStart && multi is not null)
        {
            multi.ExpectItem = false;
            multi.HasItems = item.Kind != TokenKind.Colon;
        }

        switch (item.Role)
        {
            case ItemRole.ExplodedOpen:
                _frames.Add(new Frame(FrameKind.Exploded));
                _level++;
                break;
            case ItemRole.InlineOpen:
                _frames.Add(new Frame(FrameKind.Inline));
                break;
            case ItemRole.MultiOpen:
                _frames.Add(new Frame(FrameKind.Multi));
                _level++;
                break;
            case ItemRole.PlainOpen:
                _frames.Add(new Frame(FrameKind.Plain));
                break;
            default:
                break;
        }

        if (item.Kind == TokenKind.Comma && !item.IsVerbatim && !item.Has(ItemFlags.WithHeaderComma)
            && Top is { Kind: FrameKind.Multi } top)
        {
            top.ExpectItem = true;
        }

        if (item.Has(ItemFlags.TopLevelStart))
        {
            _previousTopLevelWasUse = item.Has(ItemFlags.UseLine);
        }

        _lastWasComma = item.Kind == TokenKind.Comma && !item.IsVerbatim;
        if (item.Kind != TokenKind.EndOfFile)
        {
            _previous = item;
        }
    }

    private void AppendIndent(int level) => _out.Append(' ', level * IndentWidth);

    private string Normalized(string text) =>
        text.Contains('\r', StringComparison.Ordinal) ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", _newline, StringComparison.Ordinal) : text.Replace("\n", _newline, StringComparison.Ordinal);

    private Gap ReadGap(int start, int end, bool hasPrevious)
    {
        var lines = new List<string?>();
        string? endOfLine = null;
        int breaks = 0;
        string? segment = null;
        foreach (TriviaPiece piece in Trivia.Split(_text, TextSpan.FromBounds(start, end)))
        {
            if (piece.Kind == TriviaKind.Comment)
            {
                segment = _text.Substring(piece.Span.Start, piece.Span.Length).TrimEnd(' ', '\t');
            }
            else if (piece.Kind == TriviaKind.LineBreak)
            {
                if (breaks == 0)
                {
                    if (segment is not null)
                    {
                        if (hasPrevious)
                        {
                            endOfLine = segment;
                        }
                        else
                        {
                            lines.Add(segment);
                        }
                    }
                }
                else
                {
                    lines.Add(segment);
                }

                breaks++;
                segment = null;
            }
        }

        if (segment is not null)
        {
            if (breaks == 0 && hasPrevious)
            {
                endOfLine = segment;
            }
            else
            {
                lines.Add(segment);
            }
        }

        return new Gap(endOfLine, lines, breaks > 0);
    }
}
