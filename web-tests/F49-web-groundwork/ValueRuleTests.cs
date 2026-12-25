using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Values;

internal static class ValueRuleTests
{
    [Test]
    private static Task Each_type_accepts_and_refuses_texts_by_its_rule(CancellationToken cancellationToken)
    {
        (string Kind, string Text, bool Fits)[] rows =
        [
            ("Email", "ann@example.com", true),
            ("Email", "a.b+c@mail.example.co", true),
            ("Email", "ann.example.com", false),
            ("Email", "a@b@example.com", false),
            ("Email", "ann@localhost", false),
            ("Email", ".ann@example.com", false),
            ("Email", "a..b@example.com", false),
            ("Email", "ann@-example.com", false),
            ("Email", "ann@example.com\n", false),
            ("Email", "ann smith@example.com", false),
            ("Date", "2026-12-25", true),
            ("Date", "2028-02-29", true),
            ("Date", "2027-02-29", false),
            ("Date", "2026-13-01", false),
            ("Date", "2026-04-31", false),
            ("Date", "0000-01-01", false),
            ("Date", "26-12-25", false),
            ("Date", "2026/12/25", false),
            ("Moment", "2026-12-25T10:30:00Z", true),
            ("Moment", "2026-12-25T23:59:59Z", true),
            ("Moment", "2026-12-25T24:00:00Z", false),
            ("Moment", "2026-12-25T10:30:00", false),
            ("Moment", "2026-12-25T10:30:00+01:00", false),
            ("Moment", "2026-12-25T10:30:00.5Z", false),
            ("Moment", "2027-02-29T10:30:00Z", false),
            ("FilePath", "reports/2026/march.txt", true),
            ("FilePath", "a\\b.txt", true),
            ("FilePath", "../secret.txt", false),
            ("FilePath", "a/../../b", false),
            ("FilePath", "/etc/passwd", false),
            ("FilePath", "C:\\Windows\\win.ini", false),
            ("FilePath", "a//b", false),
            ("FilePath", "a\\\\b", false),
            ("FilePath", "notes:hidden", false),
            ("FilePath", "a\tb", false),
            ("FilePath", "CON", false),
            ("FilePath", "dir/nul.txt", false),
            ("FilePath", "COM1", false),
            ("FilePath", "name.", false),
            ("FilePath", "name ", false),
            ("FilePath", "a\0b", false),
            ("FilePath", "", false),
            ("HeaderValue", "text/html; charset=utf-8", true),
            ("HeaderValue", "", true),
            ("HeaderValue", "a\r\nSet-Cookie: x=1", false),
            ("HeaderValue", "caf\u00e9", false),
            ("HeaderValue", " padded", false),
            ("SitePath", "/orders/12?sort=up#top", true),
            ("SitePath", "/", true),
            ("SitePath", "//evil.example.com", false),
            ("SitePath", "/\\evil.example.com", false),
            ("SitePath", "https://example.com", false),
            ("SitePath", "/a/../b", false),
            ("SitePath", "/a b", false),
            ("SitePath", "/a%zz", false),
            ("WebAddress", "https://example.com/page?x=1", true),
            ("WebAddress", "https://shop.example.com:8443/", true),
            ("WebAddress", "http://example.com", false),
            ("WebAddress", "https://localhost/", false),
            ("WebAddress", "https://127.0.0.1/", false),
            ("WebAddress", "https://user:pw@example.com/", false),
            ("WebAddress", "https://printer.local/", false),
            ("WebAddress", "https://example.com:0/", false),
            ("WebAddress", "javascript:alert(1)", false),
            ("WebAddress", "https://example.com/\nx", false),
            ("WebAddress", "https://127.0.0.0x1/", false),
            ("WebAddress", "https://127.0x/", false),
            ("WebAddress", "https://0X7F.1/", false),
            ("WebAddress", "https://[::1]/", false),
            ("WebAddress", "https://2130706433/", false),
            ("WebAddress", "https://example.com./", false),
            ("WebAddress", "https://ex%61mple.com/", false),
            ("WebAddress", "https://\uff45xample.com/", false),
            ("WebAddress", "https://localhost./", false),
            ("WebAddress", "https://a.LOCALHOST/", false),
            ("WebAddress", "https://xn--bcher-kva.example/", true),
            ("WebAddress", "https://example.com/a/..%2fb", false),
            ("SitePath", "/a/%2e%2E/b", false),
            ("SitePath", "/a/.%2e%2fb", false),
            ("SitePath", "/a%5c..%5cb", false),
            ("SitePath", "/a%2f%2e", false),
            ("SitePath", "/a%2fb/v1..2", true),
            ("SitePath", "/a?next=../b", true),
            ("FilePath", "a/./b", false),
            ("FilePath", "a/com\u00b9.txt", false),
            ("FilePath", "a\ud800", false),
            ("Email", "ann@127.0.0.0x1", false),
            ("Email", "\u0430nn@example.com", false),
            ("Date", "\u0662026-12-25", false),
            ("Date", "9999-12-31", true),
            ("Date", "1900-02-29", false),
            ("HeaderValue", new string('a', 8193), false),
        ];
        foreach ((string kind, string text, bool fits) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? problem = WebValueChecks.Problem(kind, text);
            Check.Equal(fits, problem is null, kind + " " + DataText.Quote(text) + ": " + problem);
            Check.Equal(fits, WebValueChecks.Fits(text, kind), kind + " " + DataText.Quote(text));
        }

        foreach (string kind in WebValueChecks.Kinds)
        {
            Check.True(WebValueSamples.Of(kind) is { Count: > 0 } samples && samples.All(sample => WebValueChecks.Fits(sample, kind)), "the sample values of " + kind);
        }

        Check.True(WebValueChecks.Fits(WebValueChecks.Now(), WebValueChecks.Moment), "now() gives a Moment");
        (string First, string Second, bool Same)[] secrets = [("pw", "pw", true), ("pw", "pW", false), ("pw", "pw2", false), ("", "", true), ("\ud800", "\ufffd", false), ("\ud800", "\udbff", false), ("e\u0301", "\u00e9", false), ("a\0", "a", false)];
        foreach ((string first, string second, bool same) in secrets)
        {
            Check.Equal(same, SameSecret.Same(first, second), first + " and " + second);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Days_and_moments_fit_text_columns_and_the_database_date_types(CancellationToken cancellationToken)
    {
        (DatabaseEngine Engine, string Column, string Field, bool Fits)[] rows =
        [
            (DatabaseEngine.Postgres, "text", "Date", true),
            (DatabaseEngine.Postgres, "date", "Date", true),
            (DatabaseEngine.Postgres, "timestamp with time zone", "Moment", true),
            (DatabaseEngine.Postgres, "date", "Text", false),
            (DatabaseEngine.Postgres, "date", "Moment", false),
            (DatabaseEngine.SqlServer, "date", "Date", true),
            (DatabaseEngine.SqlServer, "datetimeoffset", "Moment", true),
            (DatabaseEngine.SqlServer, "nvarchar", "Moment", true),
            (DatabaseEngine.Sqlite, "text", "Date", true),
        ];
        foreach ((DatabaseEngine engine, string column, string field, bool fits) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = new DescribedCommand("select d from t", SqlUse.Read, [], [new DescribedColumn("d", column, MayBeEmpty: false)]);
            string? problem = DatabaseFit.Problem(read, engine, [], [new DatabaseField("d", field)]);
            Check.Equal(fits, problem is null, $"{engine} {column} into {field}: {problem}");
        }

        (DatabaseEngine Engine, string Parameter, string Value, bool Fits)[] written =
        [
            (DatabaseEngine.Postgres, "text", "Date", true),
            (DatabaseEngine.Postgres, "date", "Date", false),
            (DatabaseEngine.SqlServer, "date", "Date", true),
            (DatabaseEngine.SqlServer, "nvarchar", "Text", true),
        ];
        foreach ((DatabaseEngine engine, string parameter, string value, bool fits) in written)
        {
            var change = new DescribedCommand("insert into t values ($1)", SqlUse.Change, [parameter], []);
            string? problem = DatabaseFit.Problem(change, engine, [value], null);
            Check.Equal(fits, problem is null, $"{engine} {value} into {parameter}: {problem}");
        }

        return Task.CompletedTask;
    }
}
