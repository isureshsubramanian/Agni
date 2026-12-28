using System.Collections;
using System.Collections.ObjectModel;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Agni.CheckedText;
using Agni.Cli;
using Agni.Sql;
using Agni.Sql.Checks;
using Agni.Sqlite;
using Agni.Runtime;
using Agni.Semantics;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Tests.Tooling;

namespace Agni.Tests.Database;

internal static class DatabaseCheckTests
{
    [Test]
    private static Task Database_project_settings(CancellationToken stop)
    {
        (string Settings, DatabaseEngine? Engine, bool Changes, string? Error, string? Hint)[] rows =
        [
            ("", null, false, null, null),
            ("[database]\nkind = \"sqlite\"", DatabaseEngine.Sqlite, false, null, null),
            ("[database]\nkind = \"postgresql\"\nchanges = true\n[packages]\nExample = \"1.0.0\"", DatabaseEngine.Postgres, true, null, null),
            ("[packages]\nExample = \"1.0.0\"\n[database]\nchanges = false\nkind = \"sqlserver\"", DatabaseEngine.SqlServer, false, null, null),
            ("[packages]\nAgni.Database = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.Database line"),
            ("[packages]\nAgni.Sql = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.Sql line"),
            ("[packages]\nAgni.Redis = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.Redis line"),
            ("[packages]\nAgni.Sqlite = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.Sqlite line"),
            ("[packages]\nAgni.Postgres = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.Postgres line"),
            ("[packages]\nAgni.SqlServer = \"1.0.0\"", null, false, "AGNI3603", "Remove the Agni.SqlServer line"),
            ("[databse]", null, false, "AGNI3604", "[database]"),
            ("[database]", null, false, "AGNI3766", "Set kind"),
            ("[database]\nkind = \"PRIVATE\"", null, false, "AGNI3766", "sqlite"),
            ("[database]\nkind = \"sqlite\"\nchangs = true", null, false, "AGNI3765", "Use changes"),
            ("[database]\nkind = \"sqlite\"\nchanges = \"true\"", null, false, "AGNI3767", "changes = true"),
            ("[database]\nkind = \"sqlite\"\n[database]", null, false, "AGNI3768", "Keep one"),
            ("[database]\nkind = \"sqlite\"\npassword = \"PRIVATE\"", null, false, "AGNI3769", "DATABASE_URL"),
            ("kind = \"library\"\n[database]\nkind = \"sqlite\"", null, false, "AGNI3764", "library cannot use a database"),
            ("url = \"PRIVATE\"", null, false, "AGNI3769", "DATABASE_URL"),
            ("[database]\nkind = sqlite", null, false, "AGNI3766", "Set kind"),
            ("[database]\nkind = \"sqlite\"\nkind = \"postgresql\"", null, false, "AGNI3602", "Keep one kind"),
        ];
        foreach (var row in rows)
        {
            stop.ThrowIfCancellationRequested();
            ProjectFileReading reading = ProjectFileReader.Read("agni.toml", row.Settings);
            if (row.Error is null)
            {
                Check.True(reading.Succeeded, row.Settings);
                Check.Equal(row.Engine, DatabaseDescription.EngineNamed(reading.Project?.Library?.Values["kind"]));
                Check.Equal(row.Changes, reading.Project?.Library?.Values["changes"] == "true");
            }
            else
            {
                var diagnostic = reading.Diagnostics.Single();
                Check.Equal(row.Error, diagnostic.Code);
                Check.Contains(row.Hint!, diagnostic.Message);
                Check.True(!diagnostic.Message.Contains("PRIVATE", StringComparison.Ordinal), "Setting values stay out of messages.");
            }
        }

        ProjectFileReading several = ProjectFileReader.Read("agni.toml", "nam = \"x\"\n[database]\nchangs = true\nkind = \"no\"\n[packages]\nA = \"1\"\n");
        Check.Equal("AGNI3601:1,AGNI3765:3,AGNI3766:4,AGNI3609:6", string.Join(",", several.Diagnostics.Select(static d => $"{d.Code}:{d.Location.Start.Line}")), "problems come in the order of the lines");
        foreach (string way in (string[])["throw", "nothing", "a code that does not exist", "a setting that does not exist"])
        {
            SettingsAnswer answer = ProjectLibrary.From("Agni.Database", new BrokenLibrary(way), null)!.CheckSettings(new SettingsQuestion([], false));
            Check.Contains("The library Agni.Database failed", answer.Problems.Single().Message);
            Check.Equal(0, answer.Values.Count, way);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task Sqlite_describes_changes_without_running_them(CancellationToken stop)
    {
        (string Sql, string? Projection)[] rows =
        [
            ("insert into item (id) values (1)", null),
            ("insert into item (id) values (1) returning id", "select id from item"),
            ("delete from item where id = 1 returning ' returning ' as word", "select ' returning ' as word from item"),
            ("update main . \"some table\" set id = 1 where id = 2 returning id", "select id from main . \"some table\""),
        ];
        foreach (var row in rows)
        {
            var factory = new MetadataFactory();
            await using DbConnection connection = factory.CreateConnection();
            (DatabaseShape? shape, LibraryFailure? failure) = await DatabaseStructure.Describe(connection, SqliteEngine.Instance, row.Sql, true, 0, alreadyChecked: false, stop).ConfigureAwait(false);
            Check.Equal<string?>(null, failure?.Message);
            Check.Equal(row.Projection is null ? 0 : 1, shape!.Columns.Count);
            Check.Equal("explain " + row.Sql, factory.Statements[0]);
            if (row.Projection is not null)
            {
                Check.Equal(row.Projection, factory.Statements[1]);
            }

            Check.True(!factory.Statements.Contains(row.Sql), "Never execute the original change.");
        }

        (string Sql, int Code, bool Accepted, int Looks)[] reads =
        [
            ("select id from item where id = @p1", 0, true, 1),
            ("select id from item limit @p1", 20, true, 2),
            ("select id from item where id in (select id from item LIMIT (@p1) + 1)", 20, true, 2),
            ("select id from item where 'limit' = @p1", 20, false, 2),
            ("select id from item where nothing = @p1", 1, false, 1),
        ];
        foreach (var read in reads)
        {
            var factory = new MetadataFactory { RefusesEmptyValues = read.Code };
            await using DbConnection connection = factory.CreateConnection();
            (DatabaseShape? shape, LibraryFailure? failure) = await DatabaseStructure.Describe(connection, SqliteEngine.Instance, read.Sql, false, 1, alreadyChecked: false, stop).ConfigureAwait(false);
            Check.Equal(read.Accepted, failure is null);
            Check.Equal(read.Accepted ? 1 : 0, shape?.Columns.Count ?? 0);
            Check.Equal(read.Looks, factory.Statements.Count(text => text == read.Sql));
        }

        var blocking = new MetadataFactory { BlocksReader = true };
        DatabaseDriver.Use("sqlite", blocking);
        await using DbConnection slow = blocking.CreateConnection();
        (DatabaseShape? overran, LibraryFailure? limit) = await DatabaseStructure.DescribeGuarded(
            slow, SqliteEngine.Instance, "select id from item", false, 0, alreadyChecked: false, stop, seconds: 1).ConfigureAwait(false);
        Check.True(overran is null, "A describe that overruns its time must not return a shape.");
        Check.Equal("TimeLimit", limit?.Kind);
    }

    [Test]
    private static async Task Database_check_reports_missing_change_table(CancellationToken stop)
    {
        var factory = new MetadataFactory();
        DatabaseDriver.Use("sqlite", factory);
        using CliKit kit = CliKit.Open("f47-k");
        string source = Path.Combine(kit.Folder, "main.agni");
        string description = Path.Combine(kit.Folder, DatabaseDescription.FileName);
        await File.WriteAllTextAsync(source, "fn main() {}\n", stop).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), "[database]\nkind = \"sqlite\"\nchanges = true\n", stop).ConfigureAwait(false);
        await File.WriteAllTextAsync(description, "previous contents", stop).ConfigureAwait(false);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        string? previous = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:pretend");
            int code = await AgniCommandLine.RunAsync(["database", "check", source, "--json"], output, error, stop).ConfigureAwait(false);
            Check.Equal(ExitCodes.Failures, code, output.ToString() + error.ToString());
            using JsonDocument json = JsonDocument.Parse(output.ToString());
            Check.Equal("AGNI3743", json.RootElement.GetProperty("diagnostics")[0].GetProperty("code").GetString());
            Check.Contains("create table agni_changes", json.RootElement.GetProperty("setup")[0].GetString()!);
            Check.Contains("write-ahead log", json.RootElement.GetProperty("recommendation").GetString()!);
            Check.Equal("previous contents", await File.ReadAllTextAsync(description, stop).ConfigureAwait(false));
            using var refused = new StringWriter(CultureInfo.InvariantCulture);
            Check.True(await AgniCommandLine.RunAsync(["check", source], refused, refused, stop).ConfigureAwait(false) != ExitCodes.Success, "a damaged file is refused");
            Check.Contains("damaged or was changed by hand", refused.ToString());
            Check.Equal(2, factory.Statements.Count);

            factory.HasEverything = true;
            await File.WriteAllTextAsync(source, "use package \"Agni.Sql\"\n\nrecord Item { key: Int }\n\nasync fn find(db: sql.Database) -> Result<List<Item>, sql.DbError> {\n    return await db.read(sql\"select id from item where id in ($1)\", [1], most: 5)\n}\n\nfn main() {}\n", stop).ConfigureAwait(false);
            foreach (string expected in (string[])["errors", "checked", "checked"])
            {
                using var answer = new StringWriter(CultureInfo.InvariantCulture);
                code = await AgniCommandLine.RunAsync(["database", "check", source, "--json"], answer, error, stop).ConfigureAwait(false);
                using JsonDocument given = JsonDocument.Parse(answer.ToString());
                Check.Equal(expected, given.RootElement.GetProperty("status").GetString(), answer.ToString());
                Check.Equal(expected == "checked" ? ExitCodes.Success : ExitCodes.Failures, code);
                if (expected == "errors")
                {
                    JsonElement problem = given.RootElement.GetProperty("commandProblems")[0];
                    Check.Equal("select id from item where id in ($1)", problem.GetProperty("command").GetString());
                    Check.Contains("The command returns the column id", problem.GetProperty("reason").GetString()!);
                }

                await File.WriteAllTextAsync(source, (await File.ReadAllTextAsync(source, stop).ConfigureAwait(false)).Replace("key: Int", "id: Int", StringComparison.Ordinal), stop).ConfigureAwait(false);
            }

            Check.Equal("{\n  \"kind\": \"sqlite\",\n  \"changeRecord\": true,\n  \"commands\": [\n    {\n      \"use\": \"read\",\n      \"command\": \"select id from item where id in ($1)\",\n      \"sent\": \"select id from item where id in ( @p1 )\",\n      \"values\": [\n        \"unknown\"\n      ],\n      \"columns\": [\n        {\n          \"name\": \"id\",\n          \"type\": \"\",\n          \"mayBeEmpty\": false\n        }\n      ]\n    }\n  ]\n}\n",
                await File.ReadAllTextAsync(description, stop).ConfigureAwait(false));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", previous);
        }

        foreach (string way in (string[])["throw", "hang", "nothing", "no problem and nothing saved", "an unreadable answer", "a code that does not exist", "a text that does not exist"])
        {
            var broken = new BrokenLibrary(way);
            ProjectAnswer answer = await ProjectLibrary.From("Agni.Database", broken, broken, TimeSpan.FromMilliseconds(200))!
                .CheckAsync(new ProjectQuestion(new Dictionary<string, string>(), [], null), stop).ConfigureAwait(false);
            Check.True(answer.Saved is null && answer.Problems.Count == 1, "nothing is saved: " + way);
            Check.Contains("so nothing was checked and nothing was saved", answer.Problems[0].Message!);
        }
    }

    private sealed class BrokenLibrary(string way) : IProjectLibrary, IProjectCheck
    {
        public string Section => "database";

        public string SavedName => "saved.json";

        public ApprovalWords Approval { get; } = new("texts", "text", "text", "reads", "changes");

        public SettingsAnswer CheckSettings(SettingsQuestion question) => way switch
        {
            "throw" => throw new InvalidOperationException("broken"),
            "a code that does not exist" => new SettingsAnswer([new SettingProblem("AGNI0000", "x", SettingPlace.Section, -1)], new Dictionary<string, string>()),
            "a setting that does not exist" => new SettingsAnswer([new SettingProblem("AGNI3766", "x", SettingPlace.Value, 7)], new Dictionary<string, string>()),
            _ => null!,
        };

        public SettingProblem? CheckOutside(string name) => null;

        public string? ReadSaved(string saved) => null;

        public string Caution(string text) => string.Empty;

        public async Task<ProjectAnswer> CheckAsync(ProjectQuestion question, Action working, CancellationToken cancellationToken)
        {
            if (way == "hang")
            {
                await Task.Delay(Timeout.Infinite, CancellationToken.None).ConfigureAwait(false);
            }

            return way switch
            {
                "throw" => throw new InvalidOperationException("broken"),
                "no problem and nothing saved" => new ProjectAnswer([], null, "Done."),
                "an unreadable answer" => new ProjectAnswer([], "{}", "Done."),
                "a code that does not exist" => new ProjectAnswer([new ProjectProblem("AGNI0000", "x", null)], null, "Done."),
                "a text that does not exist" => new ProjectAnswer([new ProjectProblem("AGNI3742", "x", 0)], null, "Done."),
                _ => null!,
            };
        }
    }

    private sealed class MetadataFactory : DbProviderFactory
    {
        public List<string> Statements { get; } = [];

        public int RefusesEmptyValues { get; init; }

        public bool BlocksReader { get; init; }

        public bool HasEverything { get; set; }

        public override DbConnection CreateConnection() => new MetadataConnection(this);
    }

    private sealed class MetadataConnection(MetadataFactory factory) : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "pretend";
        public override string DataSource => "pretend";
        public override string ServerVersion => "1";
        public override ConnectionState State => ConnectionState.Open;
        public override void Open() { }
        public override void Close() { }
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new MetadataCommand(this, factory);
    }

    private sealed class MetadataCommand(DbConnection connection, MetadataFactory factory) : DbCommand
    {
        [AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbTransaction? DbTransaction { get; set; }
        protected override DbParameterCollection DbParameterCollection { get; } = new PretendDatabase.Parameters();
        protected override DbParameter CreateDbParameter() => new PretendDatabase.Parameter();
        public override void Cancel() { }
        public override void Prepare() => throw new NotSupportedException();
        public override int ExecuteNonQuery() => throw new NotSupportedException();
        public override object? ExecuteScalar()
        {
            factory.Statements.Add(CommandText);
            if (CommandText == "pragma journal_mode")
            {
                return "delete";
            }

            Check.True(CommandText.StartsWith("explain ", StringComparison.Ordinal)
                || CommandText.StartsWith("select 1 from sqlite_schema ", StringComparison.Ordinal), "Only metadata commands may run.");
            return factory.HasEverything ? 1L : null;
        }

        protected override async Task<DbDataReader> ExecuteDbDataReaderAsync(CommandBehavior behavior, CancellationToken cancellationToken)
        {
            if (factory.BlocksReader)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            return ExecuteDbDataReader(behavior);
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            factory.Statements.Add(CommandText);
            Check.True(CommandText.StartsWith("select ", StringComparison.Ordinal), "Only a select may be described by SQLite.");
            Check.Equal(CommandBehavior.SchemaOnly, behavior);
            if (factory.RefusesEmptyValues > 0 && Parameters.Cast<DbParameter>().Any(static value => value.Value is not 1L))
            {
                throw new PretendDatabase.Failure("refused", factory.RefusesEmptyValues);
            }

            return new MetadataReader();
        }
    }
    private sealed class MetadataReader : DbDataReader, IDbColumnSchemaGenerator
    {
        private sealed class Column : DbColumn
        {
            public Column() => ColumnName = "id";
        }

        public ReadOnlyCollection<DbColumn> GetColumnSchema() => new([new Column()]);
        public override int Depth => 0;
        public override int FieldCount => 1;
        public override bool HasRows => false;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override object this[int ordinal] => throw new NotSupportedException();
        public override object this[string name] => throw new NotSupportedException();
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
        public override Type GetFieldType(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override string GetName(int ordinal) => throw new NotSupportedException();
        public override int GetOrdinal(string name) => throw new NotSupportedException();
        public override string GetString(int ordinal) => throw new NotSupportedException();
        public override object GetValue(int ordinal) => throw new NotSupportedException();
        public override int GetValues(object[] values) => throw new NotSupportedException();
        public override bool IsDBNull(int ordinal) => throw new NotSupportedException();
        public override bool NextResult() => false;
        public override bool Read() => false;
    }

}
