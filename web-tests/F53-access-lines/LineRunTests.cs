using System.Data.Common;
using System.Diagnostics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Lines;

internal static class LineRunTests
{
    private static readonly string[] Rows =
    [
        "insert into orders (id, customer_id, total) values (1, 1, 10), (2, 2, 20), (3, 1, 30)",
        "insert into order_line (id, order_id, item) values (1, 1, 'tea'), (2, 1, 'cake'), (3, 2, 'jam')",
        "insert into notes (id, person_id, text) values (1, 2, 'from two')",
        "insert into item (id, name) values (1, 'tea'), (2, 'jam')",
    ];

    private static readonly string[] Nobody = [];

    [Test]
    private static async Task Each_person_reaches_only_their_own_rows(CancellationToken cancellationToken)
    {
        using LinesKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        const string Ones = "[Order(id: 1, total: 10), Order(id: 3, total: 30)]";
        (string Name, string Function, long? Owner, string[] Roles, object?[] Inputs, string Expected)[] rows =
        [
            ("the first person lists their orders through a recursion", "my_orders", 1, [], [], Ones),
            ("the second person lists their orders", "my_orders", 2, [], [], "[Order(id: 2, total: 20)]"),
            ("a person with a role still gets their own rows on a signed_in route", "my_orders", 1, ["Staff"], [], Ones),
            ("staff read every order", "staff_orders", 3, ["Staff"], [], "[Order(id: 1, total: 10), Order(id: 2, total: 20), Order(id: 3, total: 30)]"),
            ("an order of another person is like no order", "one_order", 1, [], [2L], "[]"),
            ("an own order is found", "one_order", 2, [], [2L], "[Order(id: 2, total: 20)]"),
            ("lines of an own order come through the parent", "order_lines", 1, [], [1L], "[Line(order_id: 1, item: \"cake\"), Line(order_id: 1, item: \"tea\")]"),
            ("lines of an order of another person are like none", "order_lines", 2, [], [1L], "[]"),
            ("a helper holding a keeper counts own orders", "tally_orders", 1, [], [], "2"),
            ("a note is written for the person asking", "add_note", 1, [], [("NoteForm", new object?[] { "from one" })], "1"),
            ("the person reads only their own note from another module", "my_notes", 1, [], [], "[NoteRow(id: 2, text: \"from one\")]"),
            ("the other person reads only theirs", "my_notes", 2, [], [], "[NoteRow(id: 1, text: \"from two\")]"),
            ("a manager reads every note", "all_notes", 9, ["Manager"], [], "[NoteRow(id: 1, text: \"from two\"), NoteRow(id: 2, text: \"from one\")]"),
            ("taking away a note of another person changes nothing", "drop_note", 2, [], [2L], "0"),
            ("the note is still there", "my_notes", 1, [], [], "[NoteRow(id: 2, text: \"from one\")]"),
            ("the owner takes their note away", "drop_note", 1, [], [2L], "1"),
            ("a manager takes away any note", "drop_any_note", 9, ["Manager"], [1L], "1"),
            ("every note is gone", "all_notes", 9, ["Manager"], [], "[]"),
            ("an open route reads a shared table", "items", null, Nobody, [], "[ItemRow(id: 1, name: \"tea\"), ItemRow(id: 2, name: \"jam\")]"),
            ("a key changes a shared table", "set_item", null, [LinesDriver.KeyMark + "StockFeed"], [2L, ("Named", new object?[] { "honey" })], "1"),
            ("nobody signed in stops before the command is sent", "my_orders", null, Nobody, [], "stop: Agni stopped the program: this database command needs $owner, the person who is asking, but nobody signed in asks at main.agni:"),
        ];
        foreach ((string name, string function, long? owner, string[] roles, object?[] inputs, string expected) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] answers = await kit.AskAsync(program, false, cancellationToken, (function, owner, roles, inputs)).ConfigureAwait(false);
            Check.True(answers[0].StartsWith(expected, StringComparison.Ordinal), name + ": expected " + expected + " but was " + answers[0]);
        }

        Check.Equal(5L, await RealSqlite.CountAsync(kit.Database, "select count(*) from agni_changes", cancellationToken).ConfigureAwait(false), "every change command is recorded");
        Check.Equal(4L, await RealSqlite.CountAsync(kit.Database, "select sum(rows_changed) from agni_changes", cancellationToken).ConfigureAwait(false), "the note of another person was not changed");
        Check.Equal(1L, await RealSqlite.CountAsync(kit.Database, "select count(*) from item where name = 'honey'", cancellationToken).ConfigureAwait(false), "the key changed the item");
    }

    [Test]
    private static async Task Two_people_at_once_never_see_each_others_rows(CancellationToken cancellationToken)
    {
        using LinesKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        (string Function, long? Owner, string[] Roles, object?[] Inputs)[] asks =
            [.. Enumerable.Range(0, 40).Select(i => (i % 4 == 3 ? "order_lines" : "my_orders", (long?)(i % 2 == 0 ? 1 : 2), Nobody, i % 4 == 3 ? new object?[] { 1L } : []))];
        string[] answers = await kit.AskAsync(program, true, cancellationToken, asks).ConfigureAwait(false);
        for (int i = 0; i < asks.Length; i++)
        {
            string expected = asks[i] switch
            {
                ("order_lines", 1, _, _) => "[Line(order_id: 1, item: \"cake\"), Line(order_id: 1, item: \"tea\")]",
                ("order_lines", _, _, _) => "[]",
                (_, 1, _, _) => "[Order(id: 1, total: 10), Order(id: 3, total: 30)]",
                _ => "[Order(id: 2, total: 20)]",
            };
            Check.Equal(expected, answers[i], "request " + i + " of person " + asks[i].Owner);
        }
    }

    [Test]
    private static async Task Commands_outside_a_request_are_plain_or_stop(CancellationToken cancellationToken)
    {
        using LinesKit kit = await OpenAsync(cancellationToken).ConfigureAwait(false);
        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        (string Name, string Function, string Expected)[] rows =
        [
            ("a command only main reaches reads every row", "count_all_orders", "3"),
            ("a command main and an open route reach runs as written", "item_text", "[ItemRow(id: 1, name: \"tea\"), ItemRow(id: 2, name: \"jam\")]"),
            ("a command only routes reach is not sent outside a request", "note_text", "stop: Agni stopped the program: this database command is checked for routes, but it ran outside a request"),
            ("a guarded helper of routes is not sent outside a request", "order_text", "stop: Agni stopped the program: this database command is checked for routes"),
        ];
        string[] bare = await kit.AskAsync(program, false, cancellationToken, (LinesDriver.UncheckedCommand, 1, Nobody, [])).ConfigureAwait(false);
        Check.True(bare[0].StartsWith("stop: Agni stopped the program: this database command was not checked for the route GET /orders", StringComparison.Ordinal), "a command nobody checked is not sent for a request: " + bare[0]);
        foreach ((string name, string function, string expected) in rows)
        {
            object?[] inputs = function == "order_text" ? [0L] : [];
            string[] answers = await kit.AskAsync(program, false, cancellationToken, (LinesDriver.OutsideMark + function, null, Nobody, inputs)).ConfigureAwait(false);
            Check.True(answers[0].StartsWith(expected, StringComparison.Ordinal), name + ": expected " + expected + " but was " + answers[0]);
        }

        async Task<string> ReachesAsync() =>
            (await kit.AskAsync(program, false, cancellationToken, (LinesDriver.Reaches, null, Nobody, [])).ConfigureAwait(false))[0];
        Check.Equal("ready", await ReachesAsync().ConfigureAwait(false), "the database of the program answers");
        await using (DbConnection holder = RealSqlite.Factory.CreateConnection()!)
        {
            holder.ConnectionString = "Data Source=" + kit.Database + ";Pooling=False";
            await holder.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using DbCommand held = holder.CreateCommand();
            held.CommandText = "begin exclusive";
            await held.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            long began = Stopwatch.GetTimestamp();
            Check.Equal("not ready", await ReachesAsync().ConfigureAwait(false), "a database file that another program holds");
            Check.True(Stopwatch.GetElapsedTime(began) < TimeSpan.FromSeconds(5), "the question to a held database file ended after " + Stopwatch.GetElapsedTime(began));
            held.CommandText = "rollback";
            await held.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Check.Equal("ready", await ReachesAsync().ConfigureAwait(false), "the database is free again");
        RealSqlite.ReleaseFiles();
        File.Move(kit.Database, kit.Database + ".away");
        Check.Equal("not ready", await ReachesAsync().ConfigureAwait(false), "the database file is gone");
        Check.True(!File.Exists(kit.Database), "the question makes no new database file");
        File.Move(kit.Database + ".away", kit.Database);
        Check.Equal("ready", await ReachesAsync().ConfigureAwait(false), "the database file is back");
    }

    private static async Task<LinesKit> OpenAsync(CancellationToken cancellationToken)
    {
        LinesKit kit = await LinesKit.OpenAsync("shop", LinesKit.Parts("shop", "shop"), cancellationToken, Rows).ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        return kit;
    }
}
