using System.Data.Common;
using System.Security.Authentication;
using Agni.Database;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseRuntimeTests
{
    private static readonly LibraryCommand Insert = new("insert original", "insert into item values (@p1)", "insert", "item", ["id"], []);
    private static readonly LibraryCommand Select = new("select original", "select text, enabled, price, id from item", "select", null, [], ["id:Int", "price:Float", "enabled:Bool", "text:Text?"]);

    [Test]
    private static async Task Connect_applies_address_and_certificate_rules(CancellationToken cancellationToken)
    {
        (string engine, string address, string key, string expected)[] cases =
        [
            ("sqlite", "sqlite:database.db", "Mode", "ReadWrite"),
            ("postgresql", "postgresql://u:p@somewhere.test/db", "SSL Mode", "VerifyFull"),
            ("postgresql", "postgresql://u:p@localhost/db", "SSL Mode", "Prefer"),
            ("sqlserver", "sqlserver://u:p@somewhere.test/db", "Trust Server Certificate", "False"),
            ("sqlserver", "sqlserver://u:p@localhost/db", "Trust Server Certificate", "True"),
        ];
        foreach ((string engine, string address, string package) in new[]
        {
            ("sqlite", "sqlite:database.db", "Microsoft.Data.Sqlite"),
            ("postgresql", "postgresql://u:p@localhost/db", "Npgsql"),
            ("sqlserver", "sqlserver://u:p@localhost/db", "Microsoft.Data.SqlClient"),
        })
        {
            object driverMissing = await ConnectInFreshRuntime(engine, address, cancellationToken).ConfigureAwait(false);
            Check.Equal("CannotConnect", (string?)driverMissing.GetType().GetProperty("Kind")!.GetValue(driverMissing));
            Check.Contains("agni add " + package, (string)driverMissing.GetType().GetProperty("Message")!.GetValue(driverMissing)!);
        }

        foreach ((string engine, string address, string key, string expected) in cases)
        {
            PretendDatabase provider = Install(engine);
            (DbConnection? connection, LibraryFailure? failure) = await DatabaseDriver.Connect(engine, address, cancellationToken).ConfigureAwait(false);
            Check.True(failure is null && connection is not null, "The plain connection should open.");
            await using var closing = connection!;
            DbConnectionStringBuilder settings = new() { ConnectionString = provider.Addresses.Single() };
            Check.Equal(expected, (string)settings[key], engine);
            if (engine == "sqlserver")
            {
                Check.Equal("True", (string)settings["Encrypt"]);
            }

            provider.OpenError = new AuthenticationException("private address");
            (_, failure) = await DatabaseDriver.Connect(engine, address, cancellationToken).ConfigureAwait(false);
            Check.Equal("NotEncrypted", failure?.Kind);
            Check.DoesNotContain("private address", failure!.Message);
        }

        (_, LibraryFailure? missing) = await DatabaseDriver.Connect("sqlite", null, cancellationToken).ConfigureAwait(false);
        Check.Equal("NoAddress", missing?.Kind);

        foreach ((string name, string reason) in new[]
        {
            ("../Agni.Database", "not trusted"),
            ("Agni.Days", "not trusted"),
            ("Agni.Drafts", "not trusted"),
        })
        {
            LibraryOpening refused = await LibraryHandle.OpenLibrary(name, [], cancellationToken).ConfigureAwait(false);
            Check.Equal("LibraryMissing", refused.FailureKind);
            Check.Contains(reason, refused.FailureMessage);
        }

        Check.True(Agni.Semantics.TextLibraries.Find("Agni.Days") is null, "the compiler refuses the sample by default");
        Agni.Semantics.TextLibraries.TrustForTests("Agni.Days");
        Check.Equal("day", Agni.Semantics.TextLibraries.Find("Agni.Days")?.Word, "tests can load the sample checker");
        LibraryHandle.TrustForTests("Agni.Drafts");
        LibraryOpening sample = await LibraryHandle.OpenLibrary("Agni.Drafts", [], cancellationToken).ConfigureAwait(false);
        Check.True(!sample.Failed, sample.FailureMessage);
    }

    private static async Task<object> ConnectInFreshRuntime(string engine, string address, CancellationToken cancellationToken)
    {
        var fresh = new System.Runtime.Loader.AssemblyLoadContext("runtime without drivers", isCollectible: true);
        try
        {
            Type driver = fresh.LoadFromAssemblyPath(typeof(DatabaseDriver).Assembly.Location).GetType(typeof(DatabaseDriver).FullName!, throwOnError: true)!;
            var connecting = (Task)driver.GetMethod("Connect")!.Invoke(null, [engine, address, cancellationToken])!;
            await connecting.ConfigureAwait(false);
            var answer = (System.Runtime.CompilerServices.ITuple)connecting.GetType().GetProperty("Result")!.GetValue(connecting)!;
            return answer[1]!;
        }
        finally
        {
            fresh.Unload();
        }
    }

    [Test]
    private static async Task Postgres_loads_plain_inserts_with_nullable_arrays(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PretendDatabase provider = Install("postgresql");
        string? previous = Environment.GetEnvironmentVariable("DATABASE_TEST_URL");
        string? previousReal = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", null);
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", "postgresql://agni_test:test@localhost/agni_runtime_test");
            AgniDatabase database = await Open("postgresql", testing: true, cancellationToken).ConfigureAwait(false);
            LibraryValues rows = new();
            for (int i = 0; i < 100; i++)
            {
                _ = (i == 1 ? rows.AddNone() : rows.AddInt(i)).EndRow();
            }

            provider.Change = static call => call.Text.Contains("unnest", StringComparison.Ordinal) ? 100 : 1;
            LibraryAnswer result = await database.ChangeMany(Insert, rows, 100).ConfigureAwait(false);
            Check.Equal(100L, result.Changed);
            var calls = provider.Commands.ToArray();
            Check.Contains("unnest($1)", calls[0].Text);
            var packed = (long?[])calls[0].Values[0]!;
            Check.Equal(100, packed.Length);
            Check.Equal<long?>(null, packed[1]);
            Check.Equal(100L, (long)calls[1].Values[2]!);
            Check.True(ReferenceEquals(calls[0].Transaction, calls[1].Transaction), "The change and its record must share a transaction.");

            provider.Commands.Clear();
            provider.Read = static _ => PretendDatabase.Rows(["text", "enabled", "price", "id"], [null, true, 1d, 2L]);
            AgniDatabase bound = (AgniDatabase)(await database.Begin().ConfigureAwait(false)).Handle;
            Check.Equal("", (await bound.Read(Select, new LibraryValues().AddInt(3), 1).ConfigureAwait(false)).FailureKind);
            var read = provider.Commands.Select(static call => call.Text).ToArray();
            Check.Contains("transaction_read_only = on", read[0]);
            Check.Contains("rollback to savepoint", read[^1]);
            Check.Equal(3L, (long)provider.Commands.ElementAt(1).Values[0]!);
            Check.Equal("", (await bound.Undo().ConfigureAwait(false)).FailureKind);
        }
        finally
        {
            await AgniDatabase.EndTest(CancellationToken.None).ConfigureAwait(false);
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", previous);
            Environment.SetEnvironmentVariable("DATABASE_URL", previousReal);
        }
    }

    [Test]
    private static async Task Test_mode_uses_savepoints_and_checks_rows(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PretendDatabase provider = Install("sqlite");
        string? previousTest = Environment.GetEnvironmentVariable("DATABASE_TEST_URL");
        string? previousReal = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            AgniDatabase unsaved = await LibraryTests.InTestAsync(async token =>
            {
                Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:production.db");
                foreach (string? denied in new[] { null, "sqlite:production.db", "sqlite:./other/../production.db" })
                {
                    Environment.SetEnvironmentVariable("DATABASE_TEST_URL", denied);
                    Check.Equal("NoAddress", (await LibraryHandle.OpenLibrary("Agni.Database", ["sqlite", Description("sqlite")], token).ConfigureAwait(false)).FailureKind);
                }

                Check.Equal(0, provider.Addresses.Count);
                Environment.SetEnvironmentVariable("DATABASE_TEST_URL", "sqlite:test.db");
                Check.Equal("StructureChanged", (await LibraryHandle.OpenLibrary("Agni.Database", ["sqlite", "{}"], token).ConfigureAwait(false)).FailureKind);
                LibraryOpening opened = await LibraryHandle.OpenLibrary("Agni.Database", ["sqlite", Description("sqlite")], token).ConfigureAwait(false);
                Check.True(!opened.Failed, opened.FailureMessage);
                var database = (AgniDatabase)opened.Handle;
                Check.True(ReferenceEquals(database, (await LibraryHandle.OpenLibrary("Agni.Database", ["sqlite", Description("sqlite")], token).ConfigureAwait(false)).Handle), "Open should return the same database.");

                string[] columns = ["TEXT", "enabled", "price", "ID"];
                (string label, object?[][] rows, string failure, int field)[] cases =
                [
                    ("valid", [[null, 1L, 12L, 2L]], "", -1),
                    ("exact float", [["name", 0L, 1L << 53, 2L]], "", -1),
                    ("text", [[12L, 1L, 12L, 2L]], "BadRow", 0),
                    ("bool", [[null, 2L, 12L, 2L]], "BadRow", 1),
                    ("float", [[null, 1L, (1L << 53) + 1, 2L]], "BadRow", 2),
                    ("int", [[null, 1L, 12L, "hidden"]], "BadRow", 3),
                    ("empty", [[null, 1L, 12L, null]], "BadRow", 3),
                    ("limit", [[null, 1L, 12L, 2L], [null, 1L, 12L, 3L]], "TooManyRows", -1),
                ];
                foreach ((string label, object?[][] rows, string failure, int field) in cases)
                {
                    provider.Read = _ => PretendDatabase.Rows(columns, rows);
                    LibraryAnswer read = await database.Read(Select, new LibraryValues().AddInts([1, 2]), 1).ConfigureAwait(false);
                    Check.Equal(failure, read.FailureKind, label);
                    if (field >= 0)
                    {
                        Check.Contains($"row 1, column {columns[field].ToLowerInvariant()}", read.FailureMessage);
                        Check.DoesNotContain("hidden", read.FailureMessage);
                        Check.Equal(0L, read.Count);
                    }
                    else if (!read.Failed)
                    {
                        Check.Equal(2L, read.IntAt(0, 0));
                        Check.Equal(label == "valid" ? 12d : 1L << 53, read.FloatAt(0, 1));
                        Check.Equal(label == "valid", read.BoolAt(0, 2));
                        Check.Equal(label == "valid", read.NoneAt(0, 3));
                    }
                }

                provider.Read = static _ => PretendDatabase.Rows(["other"]);
                Check.Equal("StructureChanged", (await database.Read(Select, new(), 1).ConfigureAwait(false)).FailureKind);
                Check.Equal("[1,2]", (string)provider.Commands.First().Values[0]!);
                Check.Equal("@p1", provider.Commands.First().Names[0]);

                AgniDatabase bound = (AgniDatabase)(await database.ForUser("tester").WithLimit(2).Begin().ConfigureAwait(false)).Handle;
                Check.Equal("NotAllowed", (await bound.Begin().ConfigureAwait(false)).FailureKind);
                Check.Equal(1L, (await bound.Change(Insert, new LibraryValues().AddInt(4), 1).ConfigureAwait(false)).Changed);
                PretendDatabase.Execution audit = provider.Commands.Last();
                Check.Equal("tester", (string)audit.Values[3]!);
                Check.Equal(Insert.Written, (string)audit.Values[1]!);
                Check.Equal(2, audit.Timeout);
                Check.Equal("BadValue", (await bound.Change(Insert, new LibraryValues().AddText("hidden\0"), 1).ConfigureAwait(false)).FailureKind);
                Check.Equal("BadValue", (await bound.Save().ConfigureAwait(false)).FailureKind);
                Check.Equal("NotAllowed", (await bound.Undo().ConfigureAwait(false)).FailureKind);
                Check.True(provider.Events.Contains("rollback agni_work"), "A failed transaction should undo its savepoint.");

                return (AgniDatabase)(await database.Begin().ConfigureAwait(false)).Handle;
            }, cancellationToken).ConfigureAwait(false);
            Check.Equal("NotAllowed", (await unsaved.Save().ConfigureAwait(false)).FailureKind);
            Check.True(provider.Events.Contains("rollback"), "Ending the test should roll back the outer transaction.");
            Check.True(provider.Events.Contains("close"), "Ending the test should close its connection.");
        }
        finally
        {
            await AgniDatabase.EndTest(CancellationToken.None).ConfigureAwait(false);
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", previousTest);
            Environment.SetEnvironmentVariable("DATABASE_URL", previousReal);
        }
    }

    [Test]
    private static async Task Writes_commit_and_rollback_and_reads_use_read_only_connections(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PretendDatabase provider = Install("sqlite");
        string? previous = Environment.GetEnvironmentVariable("DATABASE_URL");
        try
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:runtime.db");
            AgniDatabase database = await Open("sqlite", testing: false, cancellationToken).ConfigureAwait(false);
            provider.Read = static _ => PretendDatabase.Rows(["id"], [1L]);
            LibraryCommand select = new("select id", "select id", "select", null, [], ["id:Int"]);
            Check.Equal(1L, (await database.Read(select, new(), 1).ConfigureAwait(false)).Count);
            DbConnectionStringBuilder builder = new() { ConnectionString = provider.Addresses.Last() };
            Check.Equal("ReadOnly", (string)builder["Mode"]);

            (string kind, int changed, Exception? error, string terminal)[] cases =
            [
                ("", 1, null, "commit"),
                ("TooManyRows", 2, null, "rollback"),
                ("Blocked", 0, new PretendDatabase.Failure("private value", 5), "rollback"),
                ("Refused", 0, new PretendDatabase.Failure("private value", 19), "rollback"),
                ("TimeLimit", 0, new TimeoutException("private value"), "rollback"),
            ];
            foreach ((string kind, int changed, Exception? error, string terminal) in cases)
            {
                provider.Events.Clear();
                provider.Commands.Clear();
                provider.Change = _ => error is null ? changed : throw error;
                LibraryAnswer answer = await database.Change(Insert, new LibraryValues().AddInt(3), 1).ConfigureAwait(false);
                Check.Equal(kind, answer.FailureKind);
                Check.DoesNotContain("private value", answer.FailureMessage);
                Check.SameItems(new[] { "open", "begin", terminal, "close" }, provider.Events);
                Check.Equal(kind.Length == 0 ? 2 : 1, provider.Commands.Count);
                if (kind.Length == 0)
                {
                    Check.Equal("", (string)provider.Commands.Last().Values[3]!);
                }
            }

            provider.Change = static _ => 1;
            provider.SaveError = new InvalidOperationException("private value");
            Check.Equal("SaveFailed", (await database.Change(Insert, new LibraryValues().AddInt(1), 1).ConfigureAwait(false)).FailureKind);
            provider.SaveError = null;

            LibraryCommand returning = new("change returning", "update item returning id", "update", null, [], ["id:Int"]);
            Check.Equal(1L, (await database.ChangeRead(returning, new(), 1).ConfigureAwait(false)).IntAt(0, 0));

            AgniDatabase bound = (AgniDatabase)(await database.Begin().ConfigureAwait(false)).Handle;
            Task<LibraryAnswer> waiting = database.WithLimit(1).Change(Insert, new LibraryValues().AddInt(1), 1);
            Check.Equal("TimeLimit", (await waiting.ConfigureAwait(false)).FailureKind);
            Check.True(!(await bound.Undo().ConfigureAwait(false)).Failed, "The writer can be undone.");
            Check.True(!(await database.Change(Insert, new LibraryValues().AddInt(1), 1).ConfigureAwait(false)).Failed, "A canceled waiter should leave the writer queue usable.");

            AgniDatabase saved = (AgniDatabase)(await database.Begin().ConfigureAwait(false)).Handle;
            Check.Equal(1L, (await saved.Change(Insert, new LibraryValues().AddInt(5), 1).ConfigureAwait(false)).Changed);
            Check.True(!(await saved.Save().ConfigureAwait(false)).Failed, "A successful transaction should save.");
            Check.Equal("NotAllowed", (await saved.Read(select, new(), 1).ConfigureAwait(false)).FailureKind);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", previous);
        }
    }

    private static PretendDatabase Install(string engine)
    {
        PretendDatabase provider = new();
        DatabaseDriver.Use(engine, provider);
        return provider;
    }

    private static string Description(string engine) => "{\"kind\":\"" + engine + "\",\"changeRecord\":true,\"commands\":[]}";

    private static async Task<AgniDatabase> Open(string engine, bool testing, CancellationToken cancellationToken)
    {
        LibraryOpening result = await AgniDatabase.Open(engine, Description(engine), testing, cancellationToken).ConfigureAwait(false);
        Check.True(!result.Failed, result.FailureMessage);
        return (AgniDatabase)result.Handle;
    }
}
