using Agni.Sql.Checks;
using Agni.TestRunner;

namespace Agni.Tests.Database;

internal static class DatabaseDescriptionTests
{
    private const string Command = """
        {"use":"read","command":"select $1","sent":"select $1","values":["bigint"],"columns":[{"name":"id","type":"bigint","mayBeEmpty":false}]}
        """;

    private static string FileWith(string commands) =>
        "{\"kind\":\"postgresql\",\"changeRecord\":true,\"commands\":[" + commands + "]}";

    private static string SentText(string written, DatabaseEngine engine) => SqlCommands.Check(written, SqlUse.Read, engine).Command!.Sent;

    [Test]
    private static Task Description_json_has_a_stable_order_and_rejects_damaged_files(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach ((DatabaseEngine engine, string name) in new[]
        {
            (DatabaseEngine.Sqlite, "sqlite"), (DatabaseEngine.Postgres, "postgresql"), (DatabaseEngine.SqlServer, "sqlserver"),
        })
        {
            DescribedCommand later = new("select ä\r\n", SqlUse.Read, [], []) { Sent = "select ä" };
            DescribedCommand earlier = new("select $1, $2", SqlUse.Read, ["bigint", "text"], [new("b", "bigint", false), new("a", "text", true)])
            {
                Sent = SentText("select $1, $2", engine),
            };
            DescribedCommand change = new("delete from item where 1 = 1", SqlUse.Change, [], []) { Sent = "delete from item where 1 = 1" };
            DatabaseDescription description = new(engine, true, [later, earlier, change]);
            string text = description.ToText();
            Check.Contains($"\"kind\": \"{name}\"", text);
            Check.True(text.EndsWith("}\n", StringComparison.Ordinal), "End the file with a newline.");
            Check.DoesNotContain("\r", text);
            var (read, problem) = DatabaseDescription.Read(text);
            Check.True(problem is null && read is not null, problem ?? text);
            Check.Equal(engine, read!.Engine);
            Check.True(read.HasChangeRecord, "Keep the change record flag.");
            Check.SameItems(new[] { change.Written, earlier.Written, later.Written }, read.Commands.Select(static command => command.Written));
            Check.Equal(earlier.Sent, read.Find(earlier.Written, SqlUse.Read)?.Sent);
            Check.Equal(null, read.Find(earlier.Written, SqlUse.Change));
            Check.SameItems(earlier.Values, read.Commands[1].Values);
            Check.SameItems(earlier.Columns, read.Commands[1].Columns);
            Check.Equal(text, read.ToText());
            Check.Equal(text, (description with { Commands = [change, later, earlier] }).ToText());
        }

        Check.Equal("select $1", DatabaseDescription.Read(FileWith(Command)).Description?.Commands[0].Sent);
        foreach (string refusedNow in new[]
        {
            Command.Replace("select $1", "select 1; select 2", StringComparison.Ordinal),
            Command.Replace("\"use\":\"read\"", "\"use\":\"change\"", StringComparison.Ordinal),
            Command.Replace("\"use\":\"read\"", "\"use\":\"change\"", StringComparison.Ordinal).Replace("select $1", "insert into kept (a) select command from agni_changes", StringComparison.Ordinal),
        })
        {
            var (kept, problem) = DatabaseDescription.Read(FileWith(refusedNow + "," + Command));
            Check.True(problem is null, problem ?? refusedNow);
            Check.Equal("select $1", kept!.Commands.Single().Written, "an entry that the rules refuse is left out");
        }

        (string Text, string Problem)[] damaged =
        [
            ("", "invalid JSON"),
            ("{", "invalid JSON"),
            ("null", "file as an object"),
            ("{}", "missing kind"),
            (FileWith("") + "{}", "invalid JSON"),
            (FileWith("") + "/\u002A x \u002A/", "invalid JSON"),
            (FileWith(Command + ","), "invalid JSON"),
            (FileWith("false"), "command entry as an object"),
            (FileWith(Command + "," + Command), "command and use only once"),
            (FileWith("").Replace("postgresql", "postgres", StringComparison.Ordinal), "Set kind"),
            (FileWith("").Replace("true", "null", StringComparison.Ordinal), "changeRecord as true or false"),
            (FileWith("").Replace("[]", "{}", StringComparison.Ordinal), "commands as a list"),
            (FileWith("").Insert(1, "\"private-address\":1,"), "unknown key from the file"),
            (FileWith("").Insert(1, "\"kind\":\"sqlite\","), "each key in the file only once"),
            (FileWith(Command.Replace("\"read\"", "\"write\"", StringComparison.Ordinal)), "Set use"),
            (FileWith(Command.Replace("\"sent\":\"select $1\",", "", StringComparison.Ordinal)), "missing sent"),
            (FileWith(Command.Replace("\"sent\":\"select $1\"", "\"sent\":null", StringComparison.Ordinal)), "sent as text"),
            (FileWith(Command.Replace("\"sent\":\"select $1\"", "\"sent\":\"\\uD800\"", StringComparison.Ordinal)), "invalid JSON"),
            (FileWith(Command.Replace("\"sent\":\"select $1\"", "\"sent\":\"select $1 , 2\"", StringComparison.Ordinal)), "differs from the command"),
            (FileWith(Command.Replace("\"sent\":\"select $1\"", "\"sent\":\"delete from item where 1 = 1\"", StringComparison.Ordinal)), "differs from the command"),
            (FileWith(Command.Replace("\"use\":\"read\",", "\"use\":\"read\",\"extra\":true,", StringComparison.Ordinal)), "unknown key from the command entry"),
            (FileWith(Command.Replace("[\"bigint\"]", "[123]", StringComparison.Ordinal)), "value type as text"),
            (FileWith(Command.Replace("\"type\":\"bigint\",", "", StringComparison.Ordinal)), "missing type"),
            (FileWith(Command.Replace("\"name\":\"id\"", "\"name\":\"id\",\"extra\":1", StringComparison.Ordinal)), "unknown key from the column entry"),
            (FileWith(Command.Replace("\"mayBeEmpty\":false", "\"mayBeEmpty\":\"false\"", StringComparison.Ordinal)), "mayBeEmpty as true or false"),
        ];
        foreach ((string text, string expected) in damaged)
        {
            var (description, problem) = DatabaseDescription.Read(text);
            Check.True(description is null && problem is not null, text);
            Check.Contains(expected, problem!);
            Check.DoesNotContain("private-address", problem!);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Database_types_fit_values_and_fields_without_losing_precision(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (DatabaseEngine Engine, string DatabaseType, string AgniType, bool Writes, bool Reads)[] types =
        [
            (DatabaseEngine.Sqlite, "INTEGER", "Int?", true, true),
            (DatabaseEngine.Sqlite, "VARCHAR(80)", "Text", true, true),
            (DatabaseEngine.Sqlite, "DOUBLE", "Float", true, true),
            (DatabaseEngine.Sqlite, "BOOLEAN", "Bool", true, true),
            (DatabaseEngine.Sqlite, "INTEGER", "Bool", false, true),
            (DatabaseEngine.Sqlite, "BLOB", "Text", true, true),
            (DatabaseEngine.Postgres, "integer", "Int", true, true),
            (DatabaseEngine.Postgres, "smallint", "Float", false, false),
            (DatabaseEngine.Postgres, "bigint", "Int?", true, true),
            (DatabaseEngine.Postgres, "character varying(80)", "Text?", true, true),
            (DatabaseEngine.Postgres, "double precision", "Float", true, true),
            (DatabaseEngine.Postgres, "real", "Float", false, true),
            (DatabaseEngine.Postgres, "numeric(12, 2)", "Float", false, false),
            (DatabaseEngine.Postgres, "boolean", "Bool", true, true),
            (DatabaseEngine.SqlServer, "tinyint", "Int", true, true),
            (DatabaseEngine.SqlServer, "float(53)", "Float", true, true),
            (DatabaseEngine.SqlServer, "real", "Float", false, true),
            (DatabaseEngine.SqlServer, "nvarchar(max)", "Text", true, true),
            (DatabaseEngine.SqlServer, "varchar(40)", "Text", false, true),
            (DatabaseEngine.SqlServer, "bit", "Bool", true, true),
            (DatabaseEngine.SqlServer, "datetime", "Text", false, false),
            (DatabaseEngine.SqlServer, "unknown", "Text", true, true),
        ];
        foreach ((DatabaseEngine engine, string databaseType, string agniType, bool writes, bool reads) in types)
        {
            DescribedCommand command = new("select", SqlUse.Read, [databaseType], [new("Name", databaseType, false)]);
            string label = $"{engine}, {databaseType} and {agniType}";
            Check.Equal(writes, DatabaseFit.Problem(command, engine, [agniType], null) is null, "Write " + label);
            Check.Equal(reads, DatabaseFit.Problem(command, engine, [], [new("name", agniType)]) is null, "Read " + label);
        }

        foreach ((DatabaseEngine engine, string integer, string text) in new[]
        {
            (DatabaseEngine.Sqlite, "INTEGER", "TEXT"),
            (DatabaseEngine.Postgres, "bigint", "text"),
            (DatabaseEngine.SqlServer, "bigint", "nvarchar(max)"),
        })
        {
            DescribedCommand command = new("select", SqlUse.Read, [integer, text], [new("Name", text, true)]);
            Check.Equal(null, DatabaseFit.Problem(command, engine, ["List<Int>", "List<Text>"], [new("name", "Text?")]));
            Check.Contains("expects Int", DatabaseFit.Problem(command, engine, ["List<Text>"], null)!);
            Check.Contains("Add ?", DatabaseFit.Problem(command, engine, [], [new("name", "Text")])!);
            Check.Contains("matching field", DatabaseFit.Problem(command, engine, [], [])!);
            Check.Contains("matching column", DatabaseFit.Problem(command, engine, [], [new("name", "Text?"), new("extra", "Int")])!);
            DescribedCommand duplicate = command with { Columns = [new("NAME", text, false), new("Name", text, true)] };
            Check.Contains("different name", DatabaseFit.Problem(duplicate, engine, [], [new("name", "Text?")])!);
        }

        return Task.CompletedTask;
    }
}
