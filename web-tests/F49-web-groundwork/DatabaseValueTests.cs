using System.Reflection;
using System.Runtime.Loader;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;

namespace Agni.Web.Tests.Values;

internal static class DatabaseValueTests
{
    [Test]
    private static async Task Rows_give_days_moments_and_checked_texts(CancellationToken cancellationToken)
    {
        (object Value, string Type, string? Expected)[] rows =
        [
            (new DateOnly(2026, 12, 25), "Date", "2026-12-25"),
            (new DateTime(2028, 2, 29), "Date", "2028-02-29"),
            ("2026-12-25", "Date", "2026-12-25"),
            (new DateTimeOffset(2026, 12, 25, 11, 30, 0, TimeSpan.FromHours(1)), "Moment", "2026-12-25T10:30:00Z"),
            (new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), "Moment", "2026-01-02T03:04:05Z"),
            ("2026-12-25T10:30:00Z", "Moment", "2026-12-25T10:30:00Z"),
            (new DateTime(2026, 12, 25, 10, 0, 0), "Date", null),
            ("2027-02-29", "Date", null),
            (new DateTime(2026, 12, 25, 10, 30, 0, DateTimeKind.Unspecified), "Moment", null),
            (new DateTimeOffset(2026, 12, 25, 10, 30, 0, 500, TimeSpan.Zero), "Moment", null),
            ("2026-12-25 10:30", "Moment", null),
            (new DateOnly(2026, 12, 25), "Moment", null),
            (12L, "Date", null),
        ];
        foreach ((object value, string type, string? expected) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? read;
            try
            {
                read = DatabaseDays.Read(value, type);
            }
            catch (InvalidCastException)
            {
                read = null;
            }

            Check.Equal(expected, read, type + " from " + value);
        }

        var provider = new PretendDatabase();
        var settings = new DatabaseSettings(DatabaseEngine.Postgres, Changes: true, null) { IsDescribing = true };
        string programPath = await CheckedValuesKit.CompileLibrary("values_database", CheckedValuesKit.Sample("values-database"), settings, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext("checked values in a database", isCollectible: true);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        Environment.SetEnvironmentVariable("DATABASE_URL", "postgresql://u:p@localhost/values");
        try
        {
            Assembly runtime = context.LoadFromAssemblyPath(typeof(AgniDatabase).Assembly.Location);
            runtime.GetType(typeof(DatabaseDriver).FullName!, throwOnError: true)!.GetMethod(nameof(DatabaseDriver.Use))!.Invoke(null, ["postgresql", provider]);
            var opening = (Task)runtime.GetType(typeof(AgniDatabase).FullName!, throwOnError: true)!.GetMethod(nameof(AgniDatabase.Open))!
                .Invoke(null, ["postgresql", "{\"kind\":\"postgresql\",\"changeRecord\":true,\"commands\":[]}"])!;
            object opened = await Result(opening).ConfigureAwait(false);
            object database = opened.GetType().GetProperty(nameof(DatabaseOpening.Database))!.GetValue(opened)
                ?? throw new CheckFailedException("The pretend database did not open.");
            using var image = new MemoryStream(await File.ReadAllBytesAsync(programPath, cancellationToken).ConfigureAwait(false));
            Type[] types = context.LoadFromStream(image).GetTypes();
            MethodInfo Function(string name) => types.SelectMany(static t => t.GetMethods(BindingFlags.Static | BindingFlags.Public)).First(m => m.Name == name);

            (object?[] Row, string Expected)[] people =
            [
                (["ann@example.com", new DateOnly(2026, 12, 25)], "[Person(email: \"ann@example.com\", born: \"2026-12-25\")]"),
                (["ann.example.com", "2026-12-25"], "row 1, column email: the text is not an email address such as name@example.com"),
                (["ann@example.com", "2026-02-30"], "row 1, column born"),
            ];
            foreach ((object?[] row, string expected) in people)
            {
                provider.Read = call => call.Text.Contains("from person", StringComparison.Ordinal) ? PretendDatabase.Rows(["email", "born"], row) : PretendDatabase.Rows(["id"], [1L]);
                Check.Contains(expected, (string)await Result((Task)Function("people").Invoke(null, [database])!).ConfigureAwait(false));
            }

            Check.Equal(1L, (long)await Result((Task)Function("keep").Invoke(null, [database, "2026-12-25", "pw"])!).ConfigureAwait(false));
            object?[] sent = provider.Commands.First(static call => call.Text.Contains("insert into person", StringComparison.Ordinal)).Values;
            Check.SameItems<object?>(["2026-12-25", "pw"], sent, "the day and the Secret go to the database as text");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
            context.Unload();
            Directory.Delete(Path.GetDirectoryName(programPath)!, recursive: true);
        }
    }

    private static async Task<object> Result(Task waiting)
    {
        await waiting.ConfigureAwait(false);
        return waiting.GetType().GetProperty("Result")!.GetValue(waiting)!;
    }
}
