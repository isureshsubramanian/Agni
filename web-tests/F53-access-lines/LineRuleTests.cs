using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Lines;

internal static class LineRuleTests
{
    [Test]
    private static async Task Program_rules_name_the_table_the_route_and_the_lines(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> shop = LinesKit.Parts("shop", "shop");
        using LinesKit kit = await LinesKit.OpenAsync("rules", shop, cancellationToken).ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        string saved = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "agni.database.json"), cancellationToken).ConfigureAwait(false);
        const string Main = "main.agni";
        const string Stock = "stock.agni";
        const string StaffRead = "sql\"select id, total from orders order by id\"";
        const string BeforeMain = "async fn count_all_orders(";
        string intent = new string('/', 2) + " ";
        (string Name, (string File, string Old, string New)[] Changes, bool NoTables, string? Code, string[] Shows, string[] Hides)[] rows =
        [
            ("every table has its line", [], false, null, [], []),
            ("table names in other capitals", [(Main, StaffRead, "sql\"select id, total from ORDERS order by id\"")], false, null, [], []),
            ("a table without a line", [(Main, "shared \"item\"\n", string.Empty)], false, "AGNI3867",
                ["reaches the table item", "The route put \"/items/{id}\" access key StockFeed", "owned \"item.", "shared \"item\""], []),
            ("a table declared twice in two files", [(Stock, "record NoteRow {", "shared \"ORDERS\"\n\nrecord NoteRow {")], false, "AGNI3865",
                ["owned \"orders.customer_id\"", "keep one"], []),
            ("a key named as a role", [(Main, "also change Manager", "also change StockFeed")], false, "AGNI3866", ["StockFeed", "key"], []),
            ("a helper for an open and a closed route", [(Main, "    return await stock.item_text(db)\n", "    let notes: Text = await stock.note_text(db)\n    return await stock.item_text(db)\n")],
                false, "AGNI3869", ["get \"/items\" access public", "open to everyone"], ["/notes\""]),
            ("each route of a helper is checked on its own", [(Main, "async fn my_notes(db: Database) -> Text {\n    return await stock.note_text(db)", "async fn my_notes(db: Database) -> Text {\n    return await stock.every_note(db)")],
                false, "AGNI3860", ["get \"/notes\" access signed_in", "$owner"], ["/all-notes"]),
            ("a guard missing deep in a recursion", [(Main, "from orders where customer_id = $owner order by id", "from orders order by id")], false, "AGNI3860",
                ["get \"/orders\" access signed_in"], ["/staff/orders"]),
            ("a guard missing beside a keeper", [(Main, "sql\"select id, total from orders where customer_id = $owner\", most: 100)\n    match found {\n        Ok(rows) => {", "sql\"select id, total from orders\", most: 100)\n    match found {\n        Ok(rows) => {")],
                false, "AGNI3860", ["get \"/orders/tally\" access signed_in"], []),
            ("$owner that no route reaches", [(Main, BeforeMain, "async fn lonely(db: Database) -> Int {\n    let found: Result<List<Order>, DbError> = await db.read(sql\"select id, total from orders where customer_id = $owner\", most: 1)\n    match found {\n        Ok(rows) => return rows.length\n        Err(problem) => return -1\n    }\n}\n\n" + BeforeMain)],
                false, "AGNI3868", ["no route reaches", "access signed_in"], []),
            ("$owner that only main reaches", [(Main, "sql\"select id, total from orders\", most: 100)\n    match found {\n        Ok(rows) => return rows.length", "sql\"select id, total from orders where customer_id = $owner\", most: 100)\n    match found {\n        Ok(rows) => return rows.length")],
                false, "AGNI3868", ["only main or a test"], []),
            ("a route reading a view", [(Main, StaffRead, "sql\"select id, total from order_view order by id\"")], false, "AGNI3861", ["view order_view", "get \"/staff/orders\""], []),
            ("a schema in front of the table", [(Main, StaffRead, "sql\"select id, total from main.orders order by id\"")], false, "AGNI3860", ["get \"/staff/orders\""], []),
            ("a line naming a view", [(Main, "shared \"item\"\n", "shared \"item\"\nshared \"order_view\"\n")], false, "AGNI3871", ["order_view is a view"], []),
            ("a line naming a column that is not saved", [(Main, "owned \"notes.person_id\"", "owned \"notes.writer_id\"")], false, "AGNI3871", ["no column writer_id", "person_id"], []),
            ("a through line without a foreign key", [(Main, "through \"orders.id\"", "through \"item.id\"")], false, "AGNI3871", ["no foreign key from order_line.order_id to item.id"], []),
            ("an owned line on the key of an owned table", [(Main, " through \"orders.id\"", string.Empty)], false, "AGNI3871",
                ["owned \"order_line.order_id\" through \"orders.id\"", "row of orders, not a person"], []),
            ("the advice for a table that hangs on an owned table", [(Main, "owned \"order_line.order_id\" through \"orders.id\"\n", string.Empty)], false, "AGNI3867",
                ["owned \"order_line.order_id\" through \"orders.id\"", "shared \"order_line\""], ["owned \"order_line.order_id\"\n"]),
            ("the advice for a table without an owner column", [(Main, "shared \"item\"\n", string.Empty)], false, "AGNI3867", ["no column of item looks like one"], []),
            ("a table of the framework", [(Main, StaffRead, "sql\"select id, total from \\\"Agni_Sessions\\\" order by id\"")], false, "AGNI3980",
                ["Agni_Sessions", "belong to the framework", "also not from main or a test"], []),
            ("a table of the framework that only main reads", [(Main, "sql\"select id, total from orders\", most: 100)\n    match found {\n        Ok(rows) => return rows.length", "sql\"select id, total from agni_changes\", most: 100)\n    match found {\n        Ok(rows) => return rows.length")],
                false, "AGNI3980", ["agni_changes"], []),
            ("a column the database computes", [(Main, StaffRead, "sql\"select id, twice as total from orders order by id\"")], false, null, [], []),
            ("tables not saved yet", [], true, "AGNI3870", ["agni database check"], []),
            ("many rows written for the person asking", [(Main, BeforeMain, intent + "Writes two notes.\npost \"/notes/two\" access signed_in\nasync fn two_notes(db: Database) -> Int {\n    let forms: List<NoteForm> = [NoteForm(text: \"a\"), NoteForm(text: \"b\")]\n    let made: Result<Int, DbError> = await db.change_many(sql\"insert into notes (text, person_id) values ($1, $owner)\", forms, most: 2)\n    match made {\n        Ok(count) => return count\n        Err(problem) => return -1\n    }\n}\n\n" + BeforeMain)],
                false, null, [], []),
            ("a list value on a route", [(Main, BeforeMain, intent + "Lists chosen items.\nget \"/items/some\" access public\nasync fn some_items(db: Database) -> Int {\n    let wanted: List<Int> = [1, 2]\n    let found: Result<List<Named>, DbError> = await db.read(sql\"select name from item where id in ($1)\", wanted, most: 10)\n    match found {\n        Ok(rows) => return rows.length\n        Err(problem) => return -1\n    }\n}\n\n" + BeforeMain)],
                false, "AGNI3872", ["get \"/items/some\" access public", "in ($1)"], []),
        ];
        foreach ((string name, (string File, string Old, string New)[] changes, bool noTables, string? expected, string[] shows, string[] hides) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await kit.WriteAsync(LinesKit.Changed(shop, changes), cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.database.json"), noTables ? LinesKit.WithoutTables(saved) : saved, cancellationToken).ConfigureAwait(false);
            Diagnostic[] found = [.. (await kit.LoadAsync(cancellationToken).ConfigureAwait(false)).AllDiagnostics.Where(static d => d.Severity == Severity.Error)];
            string all = LinesKit.Shown(found);
            if (expected is null)
            {
                Check.SameItems([], found.Where(static d => d.Code != "AGNI3711").Select(static d => d.Code), name + ": " + all);
                continue;
            }

            Diagnostic[] own = [.. found.Where(d => d.Code == expected)];
            Check.True(own.Length == 1, name + ": one " + expected + " in\n" + all);
            string message = own[0].Message;
            foreach (string part in shows)
            {
                Check.True(message.Contains(part, StringComparison.Ordinal), name + ": the message names " + part + ":\n" + message);
            }

            foreach (string part in hides)
            {
                Check.True(!message.Contains(part, StringComparison.Ordinal), name + ": the message does not name " + part + ":\n" + message);
            }
        }

        (DatabaseEngine Engine, string Sql, bool Refused)[] names =
        [
            (DatabaseEngine.Sqlite, "select id from [AGNI_users]", true),
            (DatabaseEngine.Sqlite, "select id from `agni_users`", true),
            (DatabaseEngine.Sqlite, "select id from main . agni_users", true),
            (DatabaseEngine.Sqlite, "select id from 'agni_users'", true),
            (DatabaseEngine.Sqlite, "select id from item where name = $1", false),
            (DatabaseEngine.Sqlite, "select id from item where name = 'my agni'", false),
            (DatabaseEngine.Sqlite, "select id from my_agni_table", false),
            (DatabaseEngine.Postgres, "select id from public.\"agni_users\"", true),
            (DatabaseEngine.Postgres, "select array[(select id from agni_users)] as found", true),
            (DatabaseEngine.Postgres, "select query_to_xml('select * from agni_users', true, false, '') as found", true),
            (DatabaseEngine.Postgres, "select id from U&\"\\0061gni_users\"", true),
            (DatabaseEngine.Postgres, "select id from U&\"!0061gni_users\" uescape '!'", true),
            (DatabaseEngine.Postgres, "select flags & mask as found from item", false),
            (DatabaseEngine.SqlServer, "select 1 as [x]]'], (select max(id) from agni_users) as [y']", true),
            (DatabaseEngine.SqlServer, "select id from \uff41gni_users", true),
            (DatabaseEngine.SqlServer, "select id from [\u00e1gni_users]", true),
            (DatabaseEngine.SqlServer, "select id from dbo/\u002A \u002A/./\u002A \u002A/[agni_users]", true),
        ];
        foreach ((DatabaseEngine engine, string sql, bool refused) in names)
        {
            (SqlCommandText? command, SqlProblem? problem) = SqlCommands.Check(sql, SqlUse.Read, engine);
            Check.Equal(refused, problem is not null || command!.FrameworkName is not null, engine + ": " + sql + " " + problem?.Message);
        }
    }
}
