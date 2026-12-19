using Agni.Diagnostics;
using Agni.TestRunner;

namespace Agni.Tests.Diagnostics;

internal static class PositionTests
{
    private static void Round_trips(SourceFile file)
    {
        for (int offset = 0; offset <= file.Text.Length; offset++)
        {
            LinePosition position = file.GetPosition(offset);
            int back = file.GetOffset(position);
            bool insidePair = offset > 0 && offset < file.Text.Length && char.IsLowSurrogate(file.Text[offset]) && char.IsHighSurrogate(file.Text[offset - 1]);
            bool insideCrLf = offset > 0 && offset < file.Text.Length && file.Text[offset] == '\n' && file.Text[offset - 1] == '\r';
            if (!insidePair && !insideCrLf)
            {
                Check.Equal(offset, back, $"offset {offset} at {position}");
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Lines_end_at_lf_crlf_and_cr(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "ab\ncd\r\nef\rgh");
        Check.Equal(4, file.LineCount, "lines");
        Check.SameItems(["ab", "cd", "ef", "gh"], Enumerable.Range(1, 4).Select(file.GetLineText));
        Check.Equal(new LinePosition(1, 1), file.GetPosition(0));
        Check.Equal(new LinePosition(1, 3), file.GetPosition(2), "the line end belongs to its line");
        Check.Equal(new LinePosition(2, 1), file.GetPosition(3));
        Check.Equal(new LinePosition(2, 3), file.GetPosition(5), "at the \\r");
        Check.Equal(new LinePosition(2, 3), file.GetPosition(6), "between \\r and \\n");
        Check.Equal(new LinePosition(3, 1), file.GetPosition(7));
        Check.Equal(new LinePosition(4, 1), file.GetPosition(10), "after a lone \\r");
        Check.Equal(new LinePosition(4, 3), file.GetPosition(12), "end of text");
        Round_trips(file);
    }

    [Test]
    private static async Task Crlf_is_one_line_end_not_two(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "x\r\n\r\ny");
        Check.Equal(3, file.LineCount, "lines");
        Check.Equal(string.Empty, file.GetLineText(2), "blank middle line");
        Check.Equal(new LinePosition(3, 1), file.GetPosition(5));
    }

    [Test]
    private static async Task Empty_file_has_one_empty_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("empty.agni", string.Empty);
        Check.Equal(1, file.LineCount, "lines");
        Check.Equal(string.Empty, file.GetLineText(1), "text");
        Check.Equal(new LinePosition(1, 1), file.GetPosition(0));
        Check.Equal(0, file.GetOffset(new LinePosition(1, 1)), "back");
        Check.True(!file.TryGetOffset(new LinePosition(1, 2), out _), "no column 2");
        Check.True(!file.TryGetOffset(new LinePosition(2, 1), out _), "no line 2");
    }

    [Test]
    private static async Task Last_line_with_and_without_newline(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var without = new SourceFile("a.agni", "one\ntwo");
        Check.Equal(2, without.LineCount, "without final newline");
        Check.Equal(new LinePosition(2, 4), without.GetPosition(7), "end of text");
        Round_trips(without);

        var with = new SourceFile("b.agni", "one\ntwo\n");
        Check.Equal(3, with.LineCount, "a final newline starts an empty last line");
        Check.Equal(new LinePosition(3, 1), with.GetPosition(8), "end of text");
        Check.Equal(string.Empty, with.GetLineText(3), "empty last line");
        Round_trips(with);
    }

    [Test]
    private static async Task Non_ascii_letters_are_one_column_each(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "café = \"நன்றி\"\nx");
        Check.Equal(new LinePosition(1, 5), file.GetPosition(4), "after é");
        Check.Equal(new LinePosition(1, 9), file.GetPosition(8), "first Tamil letter");
        Check.Equal(new LinePosition(1, 14), file.GetPosition(13), "closing quote: each rune is one column");
        Check.Equal(new LinePosition(2, 1), file.GetPosition(15));
        Round_trips(file);
    }

    [Test(Smoke = true)]
    private static async Task Emoji_is_one_column_though_two_code_units(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "a🔥b");
        Check.Equal(4, file.Text.Length, "code units");
        Check.Equal(new LinePosition(1, 2), file.GetPosition(1), "the emoji");
        Check.Equal(new LinePosition(1, 2), file.GetPosition(2), "inside the pair reports the pair");
        Check.Equal(new LinePosition(1, 3), file.GetPosition(3), "the b");
        Check.Equal(3, file.GetOffset(new LinePosition(1, 3)), "back to b");
        Check.Equal(1, file.ColumnsOnFirstLine(new TextSpan(1, 2)), "emoji width");
        Round_trips(file);
    }

    [Test]
    private static async Task Tab_is_one_column(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "\t\tx");
        Check.Equal(new LinePosition(1, 3), file.GetPosition(2));
    }

    [Test]
    private static async Task Unpaired_surrogate_counts_as_one_column(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "a\uD800b");
        Check.Equal(new LinePosition(1, 3), file.GetPosition(2));
        Round_trips(file);
    }

    [Test]
    private static async Task Positions_outside_the_file_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var file = new SourceFile("a.agni", "ab\ncd");
        Check.True(file.TryGetOffset(new LinePosition(1, 3), out int lineEnd) && lineEnd == 2, "one past the last character is allowed");
        Check.True(!file.TryGetOffset(new LinePosition(1, 4), out _), "past the line end");
        Check.True(!file.TryGetOffset(new LinePosition(0, 1), out _), "line 0");
        Check.True(!file.TryGetOffset(new LinePosition(1, 0), out _), "column 0");
        Check.True(!file.TryGetOffset(new LinePosition(3, 1), out _), "line 3");
        bool threw = false;
        try
        {
            file.GetPosition(6);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Check.True(threw, "offset past the end throws");
    }

    [Test]
    private static async Task Many_lines_are_found_by_the_line_table(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string text = string.Join("\n", Enumerable.Range(1, 10_000).Select(i => "line" + i));
        var file = new SourceFile("big.agni", text);
        Check.Equal(10_000, file.LineCount, "lines");
        int offset = file.GetOffset(new LinePosition(7_777, 3));
        Check.Equal(new LinePosition(7_777, 3), file.GetPosition(offset));
        Check.Equal("line7777", file.GetLineText(7_777), "text");
    }

    [Test]
    private static async Task Spans_check_their_bounds(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var span = TextSpan.FromBounds(3, 7);
        Check.Equal(4, span.Length, "length");
        Check.Equal(7, span.End, "end");
        Check.True(new TextSpan(5, 0).IsEmpty, "point span");
        bool threw = false;
        try
        {
            _ = new TextSpan(-1, 2);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Check.True(threw, "negative start is refused");
    }
}
