using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;

namespace Agni.Web.Tests.Access;

internal static class OwnerSqlTests
{
    private static readonly OwnerAccess SignedIn = new(false, true, [], []);
    private static readonly OwnerAccess Staff = new(false, false, ["Staff"], []);
    private static readonly OwnerAccess Public = new(true, false, [], []);
    private static readonly string[] BindingTypes = ["Int", "Text", "Int"];
    private static readonly OwnerRule[] Rules =
    [
        new SharedTable("item"),
        new OwnedTable("orders", "customer_id", ["Staff"], []),
        new ThroughTable("order_line", "order_id", "orders", "id"),
    ];

    private static OwnerDatabaseStructure Structure(DatabaseEngine engine, bool company = false)
    {
        string integer = engine == DatabaseEngine.Postgres ? "integer" : "int";
        string text = engine == DatabaseEngine.SqlServer ? "nvarchar(100)" : "text";
        DescribedColumn Number(string name) => new(name, integer, false);
        DescribedColumn Text(string name) => new(name, text, false);

        OwnerTable Table(string name, params DescribedColumn[] fields) =>
            new(name, company ? [.. fields, Number("company_id")] : fields);

        return new OwnerDatabaseStructure(
            [
                new("item", [Number("id"), Text("name"), Number("price"), Number("stock")]),
                Table("orders", Number("id"), Number("customer_id"), Number("item_id"), Number("quantity"), Text("note")),
                Table("order_line", Number("id"), Number("order_id"), Number("item_id"), Number("pieces")),
                new("order_view", [Number("id"), Number("customer_id")], View: true),
                new("lonely", [Number("id")]),
            ],
            [new("order_line", ["order_id"], "orders", ["id"])],
            company ? "company_id" : null);
    }

    private static readonly OwnerRule[] WideRules =
    [
        new SharedTable("item"),
        new OwnedTable("orders", "customer_id", ["Reader", "Manager"], ["Manager", "Writer"]),
        new ThroughTable("order_line", "order_id", "orders", "id"),
    ];

    private static OwnerDatabaseStructure WideStructure(DatabaseEngine engine, bool company)
    {
        var (integer, text, moment, shipped, key, document, real) = engine switch
        {
            DatabaseEngine.Sqlite => ("int", "text", "datetime", "timestamptz", "uuid", "blob", "real"),
            DatabaseEngine.Postgres => ("integer", "character varying(100)", "timestamp(3) without time zone", "timestamp(3) with time zone", "uuid", "jsonb", "double precision"),
            _ => ("int", "nvarchar(100)", "datetime2(7)", "datetimeoffset(7)", "uniqueidentifier", "xml", "float"),
        };
        DescribedColumn Number(string name) => new(name, integer, true);
        OwnerTable Table(string name, params DescribedColumn[] fields) =>
            new(name, company ? [.. fields, Number("company_id")] : fields);
        return new OwnerDatabaseStructure(
            [
                Table("item", Number("id"), new("name", text, true), new("price", "decimal(10,2)", true), new("added", "date", true), Number("stock"), Number("best_order_id")),
                Table("orders", Number("id"), Number("customer_id"), Number("ref_id"), Number("quantity"), new("note", text, true), new("total", "numeric(10,2)", true), new("weight", real, true), new("placed", moment, true), new("shipped", shipped, true), new("public_key", key, true), new("doc", document, true)),
                Table("order_line", Number("id"), Number("order_id"), Number("item_id"), Number("pieces")),
            ],
            [
                new("order_line", ["order_id"], "orders", ["id"]),
                new("order_line", ["item_id"], "item", ["id"]),
                new("orders", ["ref_id"], "orders", ["id"]),
                new("item", ["best_order_id"], "orders", ["id"]),
            ],
            company ? "company_id" : null);
    }

    private static OwnerSqlResult Check(string sql, DatabaseEngine engine = DatabaseEngine.Sqlite, OwnerAccess? who = null) =>
        OwnerSql.Check(sql, engine, Structure(engine), Rules, who ?? SignedIn);

    [Test]
    internal static Task SampleCommandCases(CancellationToken cancellationToken) => RunTables(cancellationToken, "commands");

    [Test]
    internal static Task SavedRefusalCases(CancellationToken cancellationToken) => RunTables(cancellationToken, "closed", "leaks");

    [Test]
    internal static Task SavedOrdinaryCases(CancellationToken cancellationToken) => RunTables(cancellationToken, "ordinary", "corpus");

    [Test]
    internal static Task SqlAndBindingOrder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string command = "select id from orders where note like $3 and customer_id = $owner and note <> '@p7' and id = $9";
        foreach (var (engine, barrier, markers) in new (DatabaseEngine, string, string[])[]
        {
            (DatabaseEngine.Sqlite, " limit -1", ["@owner", "@p3", "@p9"]),
            (DatabaseEngine.Postgres, " offset 0", ["$1", "$2", "$3"]),
            (DatabaseEngine.SqlServer, "top (9223372036854775807) ", ["@owner", "@p3", "@p9"]),
        })
        {
            OwnerSqlResult result = Check(command, engine);
            string sql = Accepted(command, result);
            Require(sql.Contains(barrier, StringComparison.Ordinal), sql);
            Require(sql.Contains("'@p7'", StringComparison.Ordinal), sql);
            Require(result.Values.Select(value => value.Marker).SequenceEqual(markers), sql);
            Require(result.Values.Select(value => value.ArgumentNumber).SequenceEqual(new int?[] { null, 3, 9 }), sql);
            Require(result.Values.Select(value => value.Type).SequenceEqual(BindingTypes), sql);
        }

        const string plain = "select id from orders where customer_id = $owner and id = $1";
        string sent = Accepted(plain, Check(plain));
        Require(sent == """
            select "agni_1"."id" as "id" from (select "id", "customer_id", "item_id", "quantity", "note" from "orders" where ("orders"."customer_id" = @owner)) as "agni_1" where (("agni_1"."customer_id" = @owner) and ("agni_1"."id" = @p1))
            """, sent);

        foreach (DatabaseEngine engine in Enum.GetValues<DatabaseEngine>())
        {
            foreach (var (change, sqlServer) in new[]
            {
                ("insert into orders (customer_id) values ($owner) returning id", " output inserted.[id] as [id] values"),
                ("update orders set quantity = 2 where customer_id = $owner returning id", " output inserted.[id] as [id] where"),
                ("delete from orders where customer_id = $owner returning id", " output deleted.[id] as [id] where"),
            })
            {
                string sql = Accepted(change, Check(change, engine));
                string expected = engine switch
                {
                    DatabaseEngine.SqlServer => sqlServer,
                    _ => """ returning "id" as "id" """.TrimEnd(),
                };
                Require(sql.Contains(expected, StringComparison.Ordinal), sql);
            }
        }
        return Task.CompletedTask;
    }

    [Test]
    internal static Task SchemaAndTypes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (DatabaseEngine engine in Enum.GetValues<DatabaseEngine>())
        {
            foreach (string sql in new[]
            {
                "select id from orders where note = 1 and customer_id = $owner",
                "select id from orders where note in (1, 2) and customer_id = $owner",
                "select id from orders where note between 'a' and 3 and customer_id = $owner",
                "select id from orders where note = $1 and id = $1 and customer_id = $owner",
                "select id from orders where note in (select id from item) and customer_id = $owner",
                "select x.note from (select note from orders where customer_id = $owner) x where x.note = 2",
                "select x.value from (select $1 as value) x where x.value = 'a' and x.value = 1",
                "select note from orders where customer_id = $owner union all select id from item",
                "update orders set quantity = 'a' where customer_id = $owner",
                "insert into orders (customer_id, note) select $owner, id from item",
            })
            {
                Refused(sql, Check(sql, engine), "AGNI3862");
            }

            OwnerDatabaseStructure structure = Structure(engine);
            const string through = "select l.id from order_line l join orders o on o.id = l.order_id where o.customer_id = $owner";
            foreach (OwnerForeignKey[] keys in new OwnerForeignKey[][]
            {
                [],
                [new("order_line", ["item_id"], "orders", ["id"])],
                [new("order_line", ["order_id", "id"], "orders", ["id", "item_id"])],
            })
            {
                Refused(through, OwnerSql.Check(through, engine, structure with { ForeignKeys = keys }, Rules, SignedIn), "AGNI3861");
            }
        }
        return Task.CompletedTask;
    }

    [Test]
    internal static Task CompanyScope(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const DatabaseEngine engine = DatabaseEngine.Sqlite;
        OwnerDatabaseStructure structure = Structure(engine, company: true);
        OwnerSqlResult Compile(string sql, OwnerAccess? access = null) =>
            OwnerSql.Check(sql, engine, structure, Rules, access ?? SignedIn);

        const string read = "select * from order_line";
        OwnerSqlResult readResult = Compile(read, Staff);
        string sent = Accepted(read, readResult);
        Require(sent.Contains("""("order_line"."company_id" = @company)""", StringComparison.Ordinal), sent);
        Require(sent.Contains("""("orders"."company_id" = @company)""", StringComparison.Ordinal), sent);
        Require(readResult.Values is [{ Kind: OwnerSqlValueKind.Company, Type: "Int" }], sent);

        const string insert = "insert into orders (customer_id, note) values ($owner, $1)";
        string inserted = Accepted(insert, Compile(insert));
        Require(inserted == """insert into "orders" ("customer_id", "note", "company_id") values (@owner, @p1, @company)""", inserted);

        foreach (string command in new[]
        {
            "select company_id from orders where customer_id = $owner",
            "insert into orders (customer_id, company_id) values ($owner, 1)",
            "update orders set company_id = 1 where customer_id = $owner",
            "delete from orders where customer_id = $owner returning company_id",
        })
        {
            Refused(command, Compile(command));
        }
        return Task.CompletedTask;
    }

    [Test]
    internal static Task CallerPolicyAppliesAtEveryEntry(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        const string staffCommand = "select id from orders where id = $1";
        const string mineCommand = "select id from orders where customer_id = $owner";
        foreach (var (sql, caller, permitted) in new[]
        {
            (staffCommand, Staff, true),
            (staffCommand, SignedIn, false),
            (mineCommand, SignedIn, true),
            (mineCommand, Public, false),
            (staffCommand, new OwnerAccess(false, false, ["Staff", "Manager"], []), false),
            (staffCommand, new OwnerAccess(false, false, ["Staff"], ["Feed"]), false),
        })
        {
            AssertOutcome(sql, Check(sql, who: caller), permitted);
        }

        var functions = new Dictionary<string, (string[] Calls, string[] Commands)>(StringComparer.Ordinal)
        {
            ["find"] = ([], [staffCommand]),
            ["mine"] = (["log"], [mineCommand]),
            ["log"] = (["mine"], []),
            ["loose"] = (["find"], []),
        };
        foreach (var (entry, caller, expectedErrors) in new[]
        {
            ("loose", Staff, 0),
            ("mine", SignedIn, 0),
            ("loose", SignedIn, 1),
        })
        {
            var pending = new Stack<string>([entry]);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int errors = 0;
            while (pending.TryPop(out string? name))
            {
                if (!seen.Add(name))
                {
                    continue;
                }

                var function = functions[name];
                errors += function.Commands.Sum(command => Check(command, who: caller).Diagnostics.Count);
                foreach (string callee in function.Calls)
                {
                    pending.Push(callee);
                }
            }

            Require(errors == expectedErrors, $"Unexpected diagnostic count for route entry {entry}.");
        }

        OwnerRule[] both = [Rules[0], new OwnedTable("orders", "customer_id", ["Staff"], ["Staff"]), Rules[2]];
        const string change = "update orders set quantity = 1 where id = $1";
        Accepted(change, OwnerSql.Check(change, DatabaseEngine.Sqlite, Structure(DatabaseEngine.Sqlite), both, Staff));
        return Task.CompletedTask;
    }

    [Test]
    internal static async Task ReviewRepairs(CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        foreach (DatabaseEngine engine in Enum.GetValues<DatabaseEngine>())
        {
            foreach (string type in new[] { engine == DatabaseEngine.SqlServer ? "nvarchar(50)" : "text", "real", "uuid" })
            {
                foreach (bool company in new[] { false, true })
                {
                    OwnerDatabaseStructure structure = WideStructure(engine, company);
                    string changed = company ? "company_id" : "customer_id";
                    structure = structure with
                    {
                        Tables = [.. structure.Tables.Select(table => table with { Fields = [.. table.Fields.Select(field => field.Name == changed ? field with { Type = type } : field)] })],
                    };
                    OwnerSqlResult result = OwnerSql.Check("select id from item", engine, structure, WideRules, SignedIn);
                    if (result.Sql is not null || result.Diagnostics[0].Code != "AGNI3861" || !result.Diagnostics[0].Message.Contains("whole-number", StringComparison.Ordinal))
                    {
                        failures.Add($"{engine} accepted {changed} of type {type}.");
                    }
                }
            }
        }

        using Stream stream = typeof(OwnerSqlTests).Assembly.GetManifestResourceStream("F53-access.repairs.txt")
            ?? throw new InvalidOperationException("Missing SQL table repairs.");
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            string[] fields = line.Split('\t', 5);
            var engine = Enum.Parse<DatabaseEngine>(fields[1]);
            bool company = fields[2].StartsWith("Company:", StringComparison.Ordinal);
            OwnerAccess access = fields[2].Split(':')[^1] switch
            {
                "Me" => SignedIn,
                "Public" => Public,
                var role => new(false, false, [role], []),
            };
            OwnerSqlResult result = OwnerSql.Check(fields[3], engine, WideStructure(engine, company), WideRules, access);
            string text = result.Sql ?? $"{result.Diagnostics[0].Code} {result.Diagnostics[0].Message}";
            if (result.Sql is not null != (fields[0] == "yes") || !text.Contains(fields[4], StringComparison.Ordinal))
            {
                failures.Add($"{engine} {fields[2]} {fields[3]}{Environment.NewLine}    {text}");
            }
        }

        Require(failures.Count == 0, $"{failures.Count} failures{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static async Task RunTables(CancellationToken cancellationToken, params string[] names)
    {
        var failures = new List<string>();
        foreach (string name in names)
        {
            using Stream stream = typeof(OwnerSqlTests).Assembly.GetManifestResourceStream($"F53-access.{name}.txt")
                ?? throw new InvalidOperationException($"Missing SQL table {name}.");
            using var reader = new StreamReader(stream);
            int row = 0;
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                row++;
                string[] fields = line.Split('\t', 4);
                string command = fields[3];
                var engine = Enum.Parse<DatabaseEngine>(fields[1]);
                OwnerAccess access = fields[2] switch
                {
                    "Me" => SignedIn,
                    "Open" => Public,
                    "Staff" => Staff,
                    "Key" => new(false, false, [], ["Feed"]),
                    "StaffOrKey" => new(false, false, ["Staff"], ["Feed"]),
                    "StaffOrManager" => new(false, false, ["Staff", "Manager"], []),
                    _ => throw new InvalidOperationException($"Unknown caller {fields[2]}."),
                };
                try
                {
                    AssertOutcome(command, Check(command, engine, access), fields[0] == "yes");
                }
                catch (InvalidOperationException failure)
                {
                    failures.Add($"{name} row {row}. {failure.Message}");
                }
            }
        }

        Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static void AssertOutcome(string command, OwnerSqlResult result, bool accepted)
    {
        if (accepted)
        {
            Accepted(command, result);
        }
        else
        {
            Refused(command, result);
        }
    }

    private static string Accepted(string command, OwnerSqlResult result) =>
        result.Sql ?? throw new InvalidOperationException($"{command} refused. {string.Join(" ", result.Diagnostics.Select(diagnostic => diagnostic.Message))}");

    private static void Refused(string command, OwnerSqlResult result, string? code = null)
    {
        Require(result.Sql is null && result.Values.Count == 0, $"{command} was accepted. {result.Sql}");
        Require(result.Diagnostics is [{ Severity: Severity.Error } diagnostic]
            && diagnostic.Code.StartsWith("AGNI386", StringComparison.Ordinal)
            && (code is null || diagnostic.Code == code), $"{command} returned the wrong diagnostic.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
