using Agni.Formats;
using Agni.TestRunner;

namespace Agni.Tests.TextFunctionGroup;

internal static class DeclaredDataRows
{
    private static readonly DataField[] Schema =
    [
        new("title", DataKind.Text, MaxLength: 32),
        new("limit", DataKind.Whole, Minimum: 1, Maximum: 20),
        new("enabled", DataKind.Boolean, Required: false),
    ];

    internal static void SettingsRows(CancellationToken cancellationToken)
    {
        const string Good = "title = \"demo\"\nlimit = 20";
        var settings = Settings.Read("  limit = 1 \r\n\r\ntitle = \"a = \"\"b\"\"\" \r\nenabled = false", Schema, cancellationToken);
        Check.True(settings.Success, "settings in a different order");
        Check.Equal("a = \"b\"", settings.Value!["title"].Text);
        Check.Equal(1L, settings.Value["limit"].Whole);
        Check.Equal(false, settings.Value["enabled"].Boolean);
        var optional = Settings.Read(Good, Schema, cancellationToken);
        Check.True(optional.Success && !optional.Value.TryGetValue("enabled", out _), "absent optional key");
        const string Literal = "title = \"$HOME/file\"\nlimit=10\nenabled=yes";
        var literal = Settings.Read(Literal, Schema, cancellationToken);
        Check.Equal("$HOME/file", literal.Value!["title"].Text);
        Check.Equal(true, literal.Value["enabled"].Boolean);

        (string? Input, DataError Kind, int Row, int Column)[] errors =
        [
            (null, DataError.InvalidInput, 0, 0),
            ("title=\"demo\"", DataError.MissingField, 0, 0),
            (Good + "\n  title = \"private\"", DataError.DuplicateField, 3, 3),
            (Good + "\nprivate = 1", DataError.UnknownField, 3, 1),
            (Good + "\nLIMIT = 10", DataError.UnknownField, 3, 1),
            (Good + "\nenabled=private", DataError.InvalidValue, 3, 9),
            ("title=private", DataError.Malformed, 1, 7),
            ("title=\"private", DataError.Malformed, 1, 7),
            ("title=\"demo\" private", DataError.Malformed, 1, 7),
            ("title=\"bad\uD800\"", DataError.InvalidValue, 1, 7),
            ("title=\"bad\0\"", DataError.InvalidValue, 1, 7),
            ("title=\"" + new string('x', 33) + "\"", DataError.LimitExceeded, 1, 7),
            ("limit = 0", DataError.OutOfRange, 1, 9),
            ("limit = 21", DataError.OutOfRange, 1, 9),
            ("limit = 9223372036854775808", DataError.OutOfRange, 1, 9),
            ("limit = 1.0", DataError.InvalidValue, 1, 9),
            ("limit = +10", DataError.InvalidValue, 1, 9),
            ("limit = ١", DataError.InvalidValue, 1, 9),
            ("limit = 5\r", DataError.Malformed, 1, 10),
            ("[section]", DataError.Malformed, 1, 1),
            (new string(' ', Settings.MaxCharacters + 1), DataError.LimitExceeded, 0, 0),
        ];
        foreach (var row in errors)
        {
            var result = Settings.Read(row.Input, Schema, cancellationToken);
            Check.True(!result.Success && result.Value is null, "invalid settings never return partial data");
            Check.Equal((row.Kind, row.Row, row.Column), (result.Error!.Kind, result.Error.Row, result.Error.Column));
            Check.DoesNotContain("private", result.Error.ToString());
        }

        DataField[][] invalid =
        [
            [], [default], [Schema[0], Schema[0]], [new("1bad", DataKind.Text)], [new("x", (DataKind)9)],
            [new("x", DataKind.Whole, Minimum: 2, Maximum: 1)], [new("x", DataKind.Text, MaxLength: 4097)],
            [new("x", DataKind.Boolean, Minimum: 0)], new DataField[65],
        ];
        foreach (var fields in invalid)
        {
            Check.Equal(DataError.InvalidSchema, Settings.Read(Good, fields, cancellationToken).Error!.Kind);
            Check.Equal(DataError.InvalidSchema, Csv.Read("x", fields, cancellationToken).Error!.Kind);
        }
    }

    internal static void CsvRows(CancellationToken cancellationToken)
    {
        const string Header = "title,limit,enabled\n";
        var table = Csv.Read(Header + "\"a, \"\"b\"\"\r\nc\",1,true\r\ndemo,20,\n", Schema, cancellationToken);
        Check.True(table.Success, "quoted fields with embedded CRLF");
        Check.Equal(2, table.Value!.Count);
        Check.Equal("a, \"b\"\r\nc", table.Value[0]["title"].Text);
        Check.Equal(true, table.Value[0]["enabled"].Boolean);
        Check.Equal(20L, table.Value[1]["limit"].Whole);
        Check.True(!table.Value[1].TryGetValue("enabled", out _), "trailing empty optional field");
        Check.Equal(0, Csv.Read(Header, Schema, cancellationToken).Value!.Count);
        Check.Equal(false, Csv.Read(Header + "a,1,no", Schema, cancellationToken).Value![0]["enabled"].Boolean);

        (string? Input, DataError Kind, int Row, int Column)[] errors =
        [
            (null, DataError.InvalidInput, 0, 0),
            ("", DataError.InvalidInput, 0, 0),
            ("limit,title,enabled", DataError.HeaderMismatch, 1, 1),
            ("title,title,enabled", DataError.HeaderMismatch, 1, 2),
            (Header + "x,1", DataError.ColumnCount, 2, 3),
            (Header + "x,1,no,", DataError.ColumnCount, 2, 4),
            (Header + ",1,true", DataError.MissingField, 2, 1),
            (Header + "x,,no", DataError.MissingField, 2, 2),
            (Header + "x,0,yes", DataError.OutOfRange, 2, 2),
            (Header + "x,1,private", DataError.InvalidValue, 2, 3),
            (Header + "\"a\nb\",1,no\nc,private,yes", DataError.InvalidValue, 3, 2),
            (Header + "x,1,no\r", DataError.Malformed, 2, 3),
            (Header + "x,\"1\"after,yes", DataError.Malformed, 2, 2),
            (Header + "a\"b,1,yes", DataError.Malformed, 2, 1),
            (Header + "\"missing,1,yes", DataError.Malformed, 2, 1),
            (Header + new string('a', 33) + ",2,no", DataError.LimitExceeded, 2, 1),
            (Header + "\"" + new string('x', 4097) + "\"", DataError.LimitExceeded, 2, 1),
            (new string('x', Csv.MaxCharacters + 1), DataError.LimitExceeded, 0, 0),
        ];
        foreach (var row in errors)
        {
            var result = Csv.Read(row.Input, Schema, cancellationToken);
            Check.True(!result.Success && result.Value is null, "invalid CSV returns no partial rows");
            Check.Equal((row.Kind, row.Row, row.Column), (result.Error!.Kind, result.Error.Row, result.Error.Column));
            Check.DoesNotContain("private", result.Error.ToString());
        }

        string full = Header + string.Concat(Enumerable.Repeat("x,1,no\n", Csv.MaxDataRows));
        Check.Equal(Csv.MaxDataRows, Csv.Read(full, Schema, cancellationToken).Value!.Count);
        Check.Equal(DataError.LimitExceeded, Csv.Read(full + "x,1,no", Schema, cancellationToken).Error!.Kind);
        foreach (string text in new[] { "=1", "+3", "-1", "@sample", "\t1", "\r2", "\n3", "  =1", "\uFEFF+2", "＝4", "＋5", "－6", "＠7" })
        {
            var export = Csv.ForSpreadsheet([[text], [text]], cancellationToken);
            Check.Equal($"\"'{text}\"\r\n\"'{text}\"\r\n", export.Value, "heading and value prefixes");
        }

        string[][] rows = [["name", "note"], ["a,b", "a\"b\nc"], ["x", "a\",=1"]];
        var output = Csv.ForSpreadsheet(rows, cancellationToken);
        Check.Equal("\"name\",\"note\"\r\n\"a,b\",\"a\"\"b\nc\"\r\n\"x\",\"a\"\",=1\"\r\n", output.Value);
        var again = Csv.Read(output.Value, [new("name", DataKind.Text), new("note", DataKind.Text)], cancellationToken);
        Check.Equal("a\",=1", again.Value![1]["note"].Text);
        Check.Equal(DataError.ColumnCount, Csv.ForSpreadsheet([["a"], ["b", "c"]], cancellationToken).Error!.Kind);
        Check.Equal(DataError.InvalidValue, Csv.ForSpreadsheet([["bad\0"]], cancellationToken).Error!.Kind);
        Check.Equal(DataError.LimitExceeded, Csv.ForSpreadsheet(
            Enumerable.Repeat(new[] { new string('"', 4096) }, 129).ToArray(), cancellationToken).Error!.Kind);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.Cancel();
        Action[] operations =
        [
            () => Csv.Read(Header, Schema, stop.Token),
            () => Csv.ForSpreadsheet(rows, stop.Token),
            () => Settings.Read("", Schema, stop.Token),
        ];
        foreach (Action action in operations)
        {
            try
            {
                action();
                Check.Fail("expected cancellation");
            }
            catch (OperationCanceledException cancelled)
            {
                Check.Equal(stop.Token, cancelled.CancellationToken);
            }
        }
    }
}
