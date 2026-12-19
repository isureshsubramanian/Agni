using Agni.Diagnostics;
using Agni.TestRunner;
using Agni.Tests.Functions;

namespace Agni.Tests.Diagnostics;

internal static class PositionTests
{
    private static void Round_trips(SourceFile file, string label)
    {
        for (int offset = 0; offset <= file.Text.Length; offset++)
        {
            LinePosition position = file.GetPosition(offset);
            int back = file.GetOffset(position);
            bool insidePair = offset > 0 && offset < file.Text.Length && char.IsLowSurrogate(file.Text[offset]) && char.IsHighSurrogate(file.Text[offset - 1]);
            bool insideCrLf = offset > 0 && offset < file.Text.Length && file.Text[offset] == '\n' && file.Text[offset - 1] == '\r';
            if (!insidePair && !insideCrLf)
            {
                Check.Equal(offset, back, $"{label}: offset {offset} at {position}");
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Source_line_boundaries(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Line endings", Line_endings_set_line_counts_and_positions),
                ("Empty file", Empty_file_has_one_empty_line),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Line_endings_set_line_counts_and_positions(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Path, string Text, int LineCount, (int Offset, int Line, int Column)[] Positions,
            string[]? AllLines, int? EmptyLine, bool RoundTrip)[] cases =
        [
            ("mixed LF, CRLF and CR", "a.agni", "ab\ncd\r\nef\rgh", 4,
                [(0, 1, 1), (2, 1, 3), (3, 2, 1), (5, 2, 3), (6, 2, 3), (7, 3, 1), (10, 4, 1), (12, 4, 3)],
                ["ab", "cd", "ef", "gh"], null, true),
            ("consecutive CRLFs", "a.agni", "x\r\n\r\ny", 3, [(5, 3, 1)], null, 2, false),
            ("without final newline", "a.agni", "one\ntwo", 2, [(7, 2, 4)], null, null, true),
            ("with final newline", "b.agni", "one\ntwo\n", 3, [(8, 3, 1)], null, 3, true),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new SourceFile(row.Path, row.Text);
            Check.Equal(row.LineCount, file.LineCount, $"{row.Label}: line count");
            if (row.AllLines is not null)
            {
                Check.SameItems(row.AllLines, Enumerable.Range(1, row.LineCount).Select(file.GetLineText), row.Label);
            }

            foreach (var position in row.Positions)
            {
                Check.Equal(new LinePosition(position.Line, position.Column), file.GetPosition(position.Offset),
                    $"{row.Label}: offset {position.Offset}");
            }

            if (row.EmptyLine is int line)
            {
                Check.Equal(string.Empty, file.GetLineText(line), $"{row.Label}: empty line {line}");
            }

            if (row.RoundTrip)
            {
                Round_trips(file, row.Label);
            }
        }
    }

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

    [Test(Smoke = true)]
    private static Task Source_position_lookup(CancellationToken cancellationToken) =>
        FunctionRows.RunAsync<(string Label, Func<CancellationToken, Task> Verify)>(
            [
                ("Runes and tabs", Columns_count_runes_and_tabs),
                ("Out of bounds", Positions_outside_the_file_are_refused),
                ("Many lines", Many_lines_are_found_by_the_line_table),
            ],
            static row => row.Label,
            static (row, token) => row.Verify(token),
            cancellationToken);

    private static async Task Columns_count_runes_and_tabs(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Text, (int Offset, int Line, int Column)[] Positions, bool RoundTrip,
            (int CodeUnits, LinePosition Position, int Offset, TextSpan Span, int Width)? SurrogatePair)[] cases =
        [
            ("non-ASCII letters", "café = \"நன்றி\"\nx", [(4, 1, 5), (8, 1, 9), (13, 1, 14), (15, 2, 1)], true, null),
            ("emoji", "a🔥b", [(1, 1, 2), (2, 1, 2), (3, 1, 3)], true,
                (4, new LinePosition(1, 3), 3, new TextSpan(1, 2), 1)),
            ("tabs", "\t\tx", [(2, 1, 3)], false, null),
            ("unpaired surrogate", "a\uD800b", [(2, 1, 3)], true, null),
        ];
        foreach (var row in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = new SourceFile("a.agni", row.Text);
            foreach (var position in row.Positions)
            {
                Check.Equal(new LinePosition(position.Line, position.Column), file.GetPosition(position.Offset),
                    $"{row.Label}: offset {position.Offset}");
            }

            if (row.SurrogatePair is { } pair)
            {
                Check.Equal(pair.CodeUnits, file.Text.Length, $"{row.Label}: code units");
                Check.Equal(pair.Offset, file.GetOffset(pair.Position), $"{row.Label}: offset at {pair.Position}");
                Check.Equal(pair.Width, file.ColumnsOnFirstLine(pair.Span), $"{row.Label}: width");
            }

            if (row.RoundTrip)
            {
                Round_trips(file, row.Label);
            }
        }
    }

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
