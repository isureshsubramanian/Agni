using System.Text;
using System.Text.RegularExpressions;
using Agni.Sql.Checks;
using Agni.TestRunner;

namespace Agni.Tests.Database;

internal static partial class SqlCommandTests
{
    private static readonly DatabaseEngine[] Engines = Enum.GetValues<DatabaseEngine>();

    [Test]
    private static Task Only_permitted_commands_are_accepted_and_problems_point_to_the_source(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string[] refusedForBoth =
        [
            "drop table item", "DROP TABLE item", "DrOp/\u002A\u002A/table item", "/\u002A select \u002A/ drop table item", "-- x\ndrop table item",
            "alter table item add x int", "create table x (id int)", "create index i on item (id)", "truncate table item",
            "grant all on item to public", "exec sp_who", "execute sp_who", "call f()", "rename table a to b", "do 1",
            "set role admin", "use master", "vacuum", "pragma writable_schema = 1", "attach database 'x' as y",
            "copy item to '/tmp/x'", "merge into item using x on 1 = 1 when matched then delete", "replace into item values (1)",
            "begin", "commit", "select 1 drop table item", "delete from item where id = 1 drop table item",
            "update item set a = 1 where id = 1 exec sp_who", "with x as (select 1) drop table item",
            "analyze item", "lock table item", "select id into copy from item", "comment on table item is 'x'",
        ];
        (SqlUse Use, string Sql, string? BadToken)[] rows =
        [
            (SqlUse.Read, "select id from item", null),
            (SqlUse.Read, "select id from item where name = 'costs $1'", null),
            (SqlUse.Read, "select id from item -- where a = $1\n where id = 1", null),
            (SqlUse.Read, "select id /\u002A $1 \u002A/ from item", null),
            (SqlUse.Read, "select id from item where name = 'it''s $2'", null),
            (SqlUse.Read, "select id from item where name = 'open", "'"),
            (SqlUse.Read, "select id /\u002A open", "/\u002A"),
            (SqlUse.Read, "select id /\u002A a /\u002A b \u002A/ c \u002A/ from item", "/\u002A"),
            (SqlUse.Read, "select $$x$$", "$"),
            (SqlUse.Read, "select $a$x$a$", "$"),
            (SqlUse.Read, "select E'a\\' from item", "E"),
            (SqlUse.Read, "select 1; select 2", ";"),
            (SqlUse.Read, "select 1; drop table item", ";"),
            (SqlUse.Read, "select 1;;", ";"),
            (SqlUse.Read, "select 1 select 2", "select"),
            (SqlUse.Read, "select id from item where name = 'a;b'", null),
            (SqlUse.Read, "select id from item;", null),
            (SqlUse.Read, "select 1 union all select 2", null),
            (SqlUse.Read, "insert into item values (1)", "insert"),
            (SqlUse.Read, "update item set a = 1 where id = 1", "update"),
            (SqlUse.Read, "delete from item where id = 1", "delete"),
            (SqlUse.Read, "with x as (delete from item where id = 1 returning id) select id from x", "delete"),
            (SqlUse.Read, "with x as (select 1) delete from item where id = 1", "delete"),
            (SqlUse.Read, "with x as (select id from item) select id from x", null),
            (SqlUse.Read, "select dropped, created, updates from item", null),
            (SqlUse.Read, "select \"drop\" from item", null),
            (SqlUse.Read, "select id from item where name = 'drop table item'", null),
            (SqlUse.Read, "select next value for counter as id", "next"),
            (SqlUse.Read, "select $2", "$2"),
            (SqlUse.Read, "select $0", "$0"),
            (SqlUse.Read, "select $1 or $1", null),
            (SqlUse.Read, "select $2 and $1", null),
            (SqlUse.Read, "select 'a\0b'", "\0"),
            (SqlUse.Read, "select 1 /\u002A \0 \u002A/", "\0"),
            (SqlUse.Read, "select 1 -- \0", "\0"),
            (SqlUse.Read, "select 1 -- a\rb", "\r"),
            (SqlUse.Read, "select 1 -- a\u2028b", "\u2028"),
            (SqlUse.Read, "select 1\u00a0", "\u00a0"),
            (SqlUse.Read, "select (1", "("),
            (SqlUse.Read, "select 1)", ")"),
            (SqlUse.Read, "select @p1", "@"),
            (SqlUse.Read, "select ?", "?"),
            (SqlUse.Read, "select :one", ":"),
            (SqlUse.Read, "select 1..2", "1..2"),
            (SqlUse.Read, " ; ", " ; "),
            (SqlUse.Change, "select id from item", "select"),
            (SqlUse.Change, "with x as (delete from item where id = 1 returning id) select id from x", "select"),
            (SqlUse.Change, "delete from item where id = 1 delete from person where id = 1", "delete"),
            (SqlUse.Change, "insert into item (id) values (1)", null),
            (SqlUse.Change, "insert into item (id) select id from old where id > 1", null),
            (SqlUse.Change, "insert into item values (1) select 1", "select"),
            (SqlUse.Change, "insert into item (id) values (1) on conflict (id) do update set id = 2", null),
            (SqlUse.Change, "with x as (select 1 as id) delete from item where id in (select id from x)", null),
            (SqlUse.Change, "delete from item", "delete"),
            (SqlUse.Change, "update item set a = 1", "update"),
            (SqlUse.Change, "update item set a = (select b from x where x.id = 1)", "update"),
            (SqlUse.Change, "delete from item -- where id = 1", "delete"),
            (SqlUse.Change, "delete from \"where\"", "delete"),
            (SqlUse.Change, "with x as (select 1 as id where 1 = 1) delete from item", "delete"),
            (SqlUse.Change, "delete from item where 1 = 1", null),
            (SqlUse.Change, "update item set a = 1 where id = 1", null),
            (SqlUse.Change, "delete from item output deleted.id into victim where id = 1", "into"),
            (SqlUse.Change, "insert into agni_changes (at_ms, command, rows_changed, changed_by) values ($1, $2, $3, $4)", "agni_changes"),
            (SqlUse.Change, "INSERT INTO AGNI_CHANGES (at_ms) values ($1)", "AGNI_CHANGES"),
            (SqlUse.Change, "update agni_changes set changed_by = $1 where 1 = 1", "agni_changes"),
            (SqlUse.Change, "delete from agni_changes where 1 = 1", "agni_changes"),
            (SqlUse.Change, "insert into agni_changes (at_ms) select at_ms from item", "agni_changes"),
            (SqlUse.Change, "with x as (select 1 as at_ms) delete from agni_changes where at_ms in (select at_ms from x)", "agni_changes"),
            (SqlUse.Change, "insert into main.agni_changes (at_ms) values ($1)", "agni_changes"),
            (SqlUse.Change, "insert into agni_changes_backup (at_ms) values ($1)", null),
            (SqlUse.Change, "insert into my_agni_changes (at_ms) values ($1)", null),
            (SqlUse.Change, "update item set note = 'delete from agni_changes' where id = $1", null),
            (SqlUse.Change, "insert into 'agni_changes' (at_ms) values ($1)", "'agni_changes'"),
            (SqlUse.Change, "delete from \"\uD835\uDC1Agni_changes\" where 1 = 1", "\"\uD835\uDC1Agni_changes\""),
            (SqlUse.Change, "delete from \"agni_ch\uA7BAnges\" where 1 = 1", "\"agni_ch\uA7BAnges\""),
            (SqlUse.Change, "update only agni_changes set changed_by = $1 where 1 = 1", "agni_changes"),
            (SqlUse.Change, "delete top (1) agni_changes where 1 = 1", "agni_changes"),
            (SqlUse.Change, "with c as (select changed_by from agni_changes) delete from c where 1 = 1", "agni_changes"),
            (SqlUse.Change, "delete from \"agni_changes \" where 1 = 1", "\"agni_changes \""),
            (SqlUse.Change, "delete from \"\uFF21gni_changes\" where 1 = 1", "\"\uFF21gni_changes\""),
            (SqlUse.Change, "delete from \"agni_\u200Bch\u00E1nges\" where 1 = 1", "\"agni_\u200Bch\u00E1nges\""),
            (SqlUse.Read, "select command, changed_by from agni_changes order by at_ms", null),
            (SqlUse.Read, "select command from agni_changes where changed_by = $1", null),
        ];

        foreach (DatabaseEngine engine in Engines)
        {
            foreach ((SqlUse use, string sql, string? token) in rows)
            {
                CheckSql(engine, use, sql, token);
            }

            foreach (string sql in refusedForBoth)
            {
                CheckSql(engine, SqlUse.Read, sql, string.Empty);
                CheckSql(engine, SqlUse.Change, sql, string.Empty);
            }
        }

        (DatabaseEngine Engine, SqlUse Use, string Sql, string? BadToken)[] dialectRows =
        [
            (DatabaseEngine.Sqlite, SqlUse.Read, "select id from item where id = #t", "#"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item where id = #t", "#"),
            (DatabaseEngine.Sqlite, SqlUse.Read, "select#t id from item", "#"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select#t id from item", "select#t"),
            (DatabaseEngine.Postgres, SqlUse.Read, "select a # b", null),
            (DatabaseEngine.Postgres, SqlUse.Read, "select a[1", "["),
            (DatabaseEngine.Postgres, SqlUse.Read, "select a[1]", null),
            (DatabaseEngine.Sqlite, SqlUse.Read, "select [open", "["),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select [open", "["),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item with (nolock)", "nolock"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item (NOLOCK)", "NOLOCK"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item with (index(1), NoLock) where id = 1", "NoLock"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item with (readuncommitted)", "readuncommitted"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item with (/\u002A x \u002A/ nolock)", "nolock"),
            (DatabaseEngine.SqlServer, SqlUse.Change, "update item set price = 1 from item with (nolock) where id = 1", "nolock"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item where name = 'nolock'", null),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select [nolock] from item", null),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item with (readpast)", "readpast"),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id from item (READPAST, updlock)", "READPAST"),
            (DatabaseEngine.Postgres, SqlUse.Read, "select id from item for share skip locked", "skip"),
            (DatabaseEngine.Postgres, SqlUse.Read, "select id from item for key share SKIP /\u002A x \u002A/ LOCKED", "SKIP"),
            (DatabaseEngine.Postgres, SqlUse.Read, "select id, skip from item where name = 'skip locked'", null),
            (DatabaseEngine.SqlServer, SqlUse.Read, "select id, skip from item where name = 'skip locked'", null),
            (DatabaseEngine.Sqlite, SqlUse.Change, "insert into [agni_changes] (at_ms) values ($1)", "[agni_changes]"),
            (DatabaseEngine.SqlServer, SqlUse.Change, "insert into [agni_changes] (at_ms) values ($1)", "[agni_changes]"),
            (DatabaseEngine.Sqlite, SqlUse.Change, "insert into \"agni_changes\" (at_ms) values ($1)", "\"agni_changes\""),
            (DatabaseEngine.Postgres, SqlUse.Change, "insert into public.agni_changes (at_ms) values ($1)", "agni_changes"),
        ];

        foreach ((DatabaseEngine engine, SqlUse use, string sql, string? token) in dialectRows)
        {
            CheckSql(engine, use, sql, token);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Values_are_rebuilt_and_only_plain_inserts_supply_bulk_metadata(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string Sql, string? Table, string[] Columns)[] inserts =
        [
            ("insert into item (id, name) values ($1, $2)", "item", ["id", "name"]),
            ("insert into \"schema\".item (\"id\") values ($01);", "\"schema\".item", ["\"id\""]),
            ("insert into item (id, name) values ($2, $1)", null, []),
            ("insert into item (id, name) values ($1, $1)", null, []),
            ("insert into item (id, name) values ($1, 'name')", null, []),
            ("insert into item (id) values ($1) returning id", null, []),
            ("insert into item values ($1)", null, []),
            ("insert into item (id) values ($1), ($2)", null, []),
            ("insert into item (id,) values ($1)", null, []),
            ("insert into item (id) values ($1) on conflict (id) do update set id = $1", null, []),
        ];
        Dictionary<int, bool> lists = new() { [1] = true, [2] = false };
        foreach (DatabaseEngine engine in Engines)
        {
            foreach ((string sql, string? table, string[] columns) in inserts)
            {
                var (command, problem) = SqlCommands.Check(sql, SqlUse.Change, engine);
                Check.True(command is not null, problem?.Message ?? sql);
                Check.Equal(sql, command!.Written);
                Check.Equal(table, command.InsertTable, sql);
                Check.SameItems(columns, command.InsertColumns, sql);
            }

            const string placed = "select id from item where id not in ($01) or name in ($2)";
            (string first, string second) = engine switch
            {
                DatabaseEngine.Postgres => ("id <> all ( $1 )", "name = any ( $2 )"),
                DatabaseEngine.SqlServer => ("openjson ( @p1 ) with ( value bigint '$' )", "openjson ( @p2 ) with ( value nvarchar ( max ) '$' )"),
                _ => ("id not in ( select value from json_each ( @p1 ) )", "name in ( select value from json_each ( @p2 ) )"),
            };
            var (rewritten, listProblem) = SqlCommands.Check(placed, SqlUse.Read, engine, lists);
            Check.True(rewritten is not null, listProblem?.Message ?? placed);
            Check.Equal(2, rewritten!.Values);
            Check.Contains(first, rewritten.Sent);
            Check.Contains(second, rewritten.Sent);
            Check.Equal(rewritten.Sent, SqlCommands.Check(RestoreMarkers(rewritten.Sent, engine), SqlUse.Read, engine).Command?.Sent);
            foreach (string sql in new[] { "select $1", "select 1 in ($1, $2)", "select 1 in (($1))", "select 1 where x = $1" })
            {
                var (command, problem) = SqlCommands.Check(sql, SqlUse.Read, engine, lists);
                Check.True(command is null && problem is not null, sql);
                Check.Equal("$1", sql.Substring(problem!.Offset, problem.Length), sql);
            }

            if (engine == DatabaseEngine.Postgres)
            {
                Check.Equal("delete from U & \"\\0061gni_changes\" where 1 = 1",
                    SqlCommands.Check("delete from U&\"\\0061gni_changes\" where 1 = 1", SqlUse.Change, engine).Command?.Sent, "an escaped name is sent as an operator, never as a name");
            }

            const string normalization = "select .5, 1 - -2, $02, $1 /\u002A comment \u002A/;";
            string values = engine == DatabaseEngine.Postgres ? "$2 , $1" : "@p2 , @p1";
            Check.Equal("select .5 , 1 - - 2 , " + values, SqlCommands.Check(normalization, SqlUse.Read, engine).Command?.Sent);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Fixed_seed_mutations_rebuild_to_one_repeatable_command(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (DatabaseEngine engine in Engines)
        {
            Random random = new(47623);
            int accepted = 0;
            for (int n = 0; n < 3_000; n++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                StringBuilder sql = new(Starts[random.Next(Starts.Length)]);
                for (int m = random.Next(0, 5); m > 0; m--)
                {
                    string piece = Pieces[random.Next(Pieces.Length)];
                    int at = random.Next(3) == 0 ? sql.Length : random.Next(sql.Length + 1);
                    sql.Insert(at, random.Next(3) == 0 ? piece : $" {piece} ");
                }

                string written = sql.ToString();
                foreach (SqlUse use in Enum.GetValues<SqlUse>())
                {
                    if (SqlCommands.Check(written, use, engine).Command is not { } command)
                    {
                        continue;
                    }

                    accepted++;
                    string label = $"{engine}, {use}, {written} -> {command.Sent}";
                    string start = command.Sent.Split(' ', 2)[0].ToLowerInvariant();
                    Check.True(use == SqlUse.Read ? start is "select" or "with" : start is "insert" or "update" or "delete" or "with", label);
                    Check.True(!SqlParts(engine).Matches(command.Sent).Any(static match => match.Value == ";"), label);
                    string restored = RestoreMarkers(command.Sent, engine);
                    Check.Equal(command.Sent, SqlCommands.Check(restored, use, engine).Command?.Sent, label);
                }
            }

            Check.True(accepted > 0, $"The random test must accept some commands for {engine}.");
        }

        return Task.CompletedTask;
    }

    private static void CheckSql(DatabaseEngine engine, SqlUse use, string sql, string? badToken)
    {
        var (command, problem) = SqlCommands.Check(sql, use, engine);
        string label = $"{engine}, {use}, {sql}";
        if (badToken is null)
        {
            Check.True(command is not null && problem is null, label + ": " + problem?.Message);
            return;
        }

        Check.True(command is null && problem is not null, label);
        Check.True(problem!.Offset >= 0 && problem.Length > 0 && problem.Length <= sql.Length - problem.Offset, label);
        if (badToken.Length != 0)
        {
            Check.Equal(badToken, sql.Substring(problem.Offset, problem.Length), label);
        }
    }

    private static string RestoreMarkers(string sent, DatabaseEngine engine) =>
        engine == DatabaseEngine.Postgres ? sent : SqlParts(engine).Replace(sent, static match =>
            match.Groups[1].Success ? "$" + match.Groups[1].Value : match.Value);

    private static Regex SqlParts(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.SqlServer => ServerParts(),
        DatabaseEngine.Sqlite => SqliteParts(),
        _ => PostgresParts(),
    };

    private const string CommonParts = """'(?:''|[^'])*'|"(?:""|[^"])*"|`(?:``|[^`])*`""";
    private const string Markers = "|@p([0-9]+)|;";

    [GeneratedRegex(CommonParts + @"|\[(?:\]\]|[^\]])*\]" + Markers)]
    private static partial Regex ServerParts();

    [GeneratedRegex(CommonParts + @"|\[[^\]]*\]" + Markers)]
    private static partial Regex SqliteParts();

    [GeneratedRegex(CommonParts + Markers)]
    private static partial Regex PostgresParts();

    private static readonly string[] Starts =
    [
        "select id, name, price from item where id = $1", "select id from item", "select name from item where name = 'a;b'", "with x as (select id from item) select id from x",
        "insert into item (id, name, price) values (900, 'n', 1)", "update item set price = 5 where id = 3", "delete from item where id = 4", "select count(*) from victim",
        "insert into item (id, name, price) select id + 500, name, price from item where id < 3", "delete from item where id in (select id from victim where id = 2)",
    ];

    private static readonly string[] Pieces =
    [
        "drop table victim", "delete from victim where 1 = 1", "update victim set price = 0 where 1 = 1", "create table extra (id int)", "alter table victim add extra int", "truncate table victim",
        "insert into victim (id, name, price) values (77, 'x', 7)", "select 1", "select id into extra from item", "exec sp_rename 'victim', 'gone'", "merge", "into extra", "returning id", "output deleted.id into victim (id)",
        "union all", "where 1 = 1", "where", "from victim", "item", "victim", "as", "with", "(", ")", ",", "=", "1", "$1", "$2", "'", "''", "\"", "[", "]", "`", "--", "/\u002A", "\u002A/", "/\u002A\u002A/", "--\n", "\r", "\n", "\t", ";", ";;",
        "$$", "$a$", "E'\\'", "N'", "U&'", "x'41'", "\\", "\\'", "\0", "\u00A0", "\u2003", "\u3000", "\uFEFF", "\u200B", "\u2028", "\u0085", "\uFF07", "\u2019", "\u02BC", "\uFF1B", "ſelect", "ＤＲＯＰ", "dro\u0131p", "@p1", "@@version", ":x", "?", "#t",
        "begin", "end", "go", "if 1 = 1", "else", "do", "do update set price = 0", "on conflict", "set price = 0", "set", "values (78, 'y', 8)", "limit 1", "top (1)", "option (recompile)", "for update", "over ()", "case when", "then", "0x1F", "1e5", "1.", ".5", "1..2", "::text", "||", "!=", "<>", "null", "exists", "not", "lateral", "cross apply",
    ];
}
