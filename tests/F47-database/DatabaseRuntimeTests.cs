using System.Data.Common;
using System.Diagnostics;
using System.Security.Authentication;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseRuntimeTests
{
    private static readonly DatabaseCommand Insert = new("insert original", "insert into item values (@p1)", "insert", "item", ["id"], []);
    private static readonly DatabaseCommand Select = new("select original", "select text, enabled, price, id from item", "select", null, [], ["id:Int", "price:Float", "enabled:Bool", "text:Text?"]);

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
            ("sqlserver", "sqlserver://u:p@localhost/db", "Max Pool Size", "40"),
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
            (DbConnection? connection, DatabaseFailure? failure) = await DatabaseDriver.Connect(engine, address, cancellationToken).ConfigureAwait(false);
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

        (_, DatabaseFailure? missing) = await DatabaseDriver.Connect("sqlite", null, cancellationToken).ConfigureAwait(false);
        Check.Equal("NoAddress", missing?.Kind);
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
            AgniDatabase.ForTests = true;
            Environment.SetEnvironmentVariable("DATABASE_URL", null);
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", "postgresql://agni_test:test@localhost/agni_runtime_test");
            AgniDatabase database = await Open("postgresql").ConfigureAwait(false);
            DatabaseValues rows = new();
            for (int i = 0; i < 100; i++)
            {
                _ = (i == 1 ? rows.AddNone() : rows.AddInt(i)).EndRow();
            }

            provider.Change = static call => call.Text.Contains("unnest", StringComparison.Ordinal) ? 100 : 1;
            DatabaseAnswer result = await database.ChangeMany(Insert, rows, 100).ConfigureAwait(false);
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
            AgniDatabase bound = (await database.Begin().ConfigureAwait(false)).Database;
            Check.Equal("", (await bound.Read(Select, new DatabaseValues().AddInt(3), 1).ConfigureAwait(false)).FailureKind);
            var read = provider.Commands.Select(static call => call.Text).ToArray();
            Check.Contains("transaction_read_only = on", read[0]);
            Check.Contains("rollback to savepoint", read[^1]);
            Check.Equal(3L, (long)provider.Commands.ElementAt(1).Values[0]!);
            Check.Equal("", (await bound.Undo().ConfigureAwait(false)).FailureKind);
        }
        finally
        {
            await AgniDatabase.EndTest().ConfigureAwait(false);
            AgniDatabase.ForTests = false;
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
            AgniDatabase.ForTests = true;
            Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:production.db");
            foreach (string? denied in new[] { null, "sqlite:production.db", "sqlite:./other/../production.db" })
            {
                Environment.SetEnvironmentVariable("DATABASE_TEST_URL", denied);
                Check.Equal("NoAddress", (await AgniDatabase.Open("sqlite", Description("sqlite")).ConfigureAwait(false)).FailureKind);
            }

            Check.Equal(0, provider.Addresses.Count);
            Environment.SetEnvironmentVariable("DATABASE_TEST_URL", "sqlite:test.db");
            Check.Equal("StructureChanged", (await AgniDatabase.Open("sqlite", "{}").ConfigureAwait(false)).FailureKind);
            AgniDatabase database = await Open("sqlite").ConfigureAwait(false);
            Check.True(ReferenceEquals(database, await Open("sqlite").ConfigureAwait(false)), "Open should return the same database.");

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
                DatabaseAnswer read = await database.Read(Select, new DatabaseValues().AddInts([1, 2]), 1).ConfigureAwait(false);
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

            AgniDatabase bound = (await database.ForUser("tester").WithLimit(2).Begin().ConfigureAwait(false)).Database;
            Check.Equal("NotAllowed", (await bound.Begin().ConfigureAwait(false)).FailureKind);
            Check.Equal(1L, (await bound.Change(Insert, new DatabaseValues().AddInt(4), 1).ConfigureAwait(false)).Changed);
            PretendDatabase.Execution audit = provider.Commands.Last();
            Check.Equal("tester", (string)audit.Values[3]!);
            Check.Equal(Insert.Written, (string)audit.Values[1]!);
            Check.Equal(1, audit.Timeout);
            Check.Equal("BadValue", (await bound.Change(Insert, new DatabaseValues().AddText("hidden\0"), 1).ConfigureAwait(false)).FailureKind);
            Check.Equal("BadValue", (await bound.Save().ConfigureAwait(false)).FailureKind);
            Check.Equal("NotAllowed", (await bound.Undo().ConfigureAwait(false)).FailureKind);
            Check.True(provider.Events.Contains("rollback agni_work"), "A failed transaction should undo its savepoint.");

            AgniDatabase unsaved = (await database.Begin().ConfigureAwait(false)).Database;
            await AgniDatabase.EndTest().ConfigureAwait(false);
            Check.Equal("NotAllowed", (await unsaved.Save().ConfigureAwait(false)).FailureKind);
            Check.True(provider.Events.Contains("rollback"), "Ending the test should roll back the outer transaction.");
            Check.True(provider.Events.Contains("close"), "Ending the test should close its connection.");
        }
        finally
        {
            await AgniDatabase.EndTest().ConfigureAwait(false);
            AgniDatabase.ForTests = false;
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
            AgniDatabase database = await Open("sqlite").ConfigureAwait(false);
            provider.Read = static _ => PretendDatabase.Rows(["id"], [1L]);
            DatabaseCommand select = new("select id", "select id", "select", null, [], ["id:Int"]);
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
                DatabaseAnswer answer = await database.Change(Insert, new DatabaseValues().AddInt(3), 1).ConfigureAwait(false);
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
            Check.Equal("SaveFailed", (await database.Change(Insert, new DatabaseValues().AddInt(1), 1).ConfigureAwait(false)).FailureKind);
            provider.SaveError = null;

            DatabaseCommand returning = new("change returning", "update item returning id", "update", null, [], ["id:Int"]);
            Check.Equal(1L, (await database.ChangeRead(returning, new(), 1).ConfigureAwait(false)).IntAt(0, 0));

            AgniDatabase bound = (await database.Begin().ConfigureAwait(false)).Database;
            Task<DatabaseAnswer> waiting = database.WithLimit(1).Change(Insert, new DatabaseValues().AddInt(1), 1);
            Check.Equal("TimeLimit", (await waiting.ConfigureAwait(false)).FailureKind);
            Check.True(!(await bound.Undo().ConfigureAwait(false)).Failed, "The writer can be undone.");
            Check.True(!(await database.Change(Insert, new DatabaseValues().AddInt(1), 1).ConfigureAwait(false)).Failed, "A canceled waiter should leave the writer queue usable.");

            AgniDatabase saved = (await database.Begin().ConfigureAwait(false)).Database;
            Check.Equal(1L, (await saved.Change(Insert, new DatabaseValues().AddInt(5), 1).ConfigureAwait(false)).Changed);
            Check.True(!(await saved.Save().ConfigureAwait(false)).Failed, "A successful transaction should save.");
            Check.Equal("NotAllowed", (await saved.Read(select, new(), 1).ConfigureAwait(false)).FailureKind);
            provider.Events.Clear();
            await Forget(database).ConfigureAwait(false);
            provider.Commands.Clear();
            for (int i = 0; i < 100 && !provider.Events.Contains("close"); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            }

            Check.Equal("open begin rollback close", string.Join(" ", provider.Events), "a forgotten transaction is rolled back after collection");
            await A_busy_file_is_waited_for_in_short_parts(provider, database, select, cancellationToken).ConfigureAwait(false);
            await An_interrupt_is_repeated_until_the_work_ends(provider, database, select, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", previous);
        }
    }

    private static async Task A_busy_file_is_waited_for_in_short_parts(
        PretendDatabase provider, AgniDatabase database, DatabaseCommand select, CancellationToken cancellationToken)
    {
        int busyTurns = int.MaxValue;
        void Busy(int seconds)
        {
            if (Interlocked.Decrement(ref busyTurns) >= 0)
            {
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
                throw new PretendDatabase.Failure("private value", 5);
            }
        }

        Func<PretendDatabase.Execution, DbDataReader> read = provider.Read;
        provider.Read = call =>
        {
            Busy(call.Timeout);
            return read(call);
        };
        provider.Change = call =>
        {
            Busy(call.Timeout);
            return 1;
        };
        async Task<string> Kind(string work, int limit)
        {
            AgniDatabase used = database.WithLimit(limit);
            provider.Starting = work == "begin" ? Busy : static _ => { };
            return work switch
            {
                "read" => (await used.Read(select, new(), 1).ConfigureAwait(false)).FailureKind,
                "change" => (await used.Change(Insert, new DatabaseValues().AddInt(1), 1).ConfigureAwait(false)).FailureKind,
                _ => (await used.Begin().ConfigureAwait(false)).FailureKind,
            };
        }

        foreach (string work in new[] { "read", "change", "begin" })
        {
            string? seen = null;
            long started = Stopwatch.GetTimestamp();
            ContainedResult result = await ContainedWork.Run(async () => seen = await Kind(work, 4).ConfigureAwait(false),
                TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
            Check.Equal(ContainedEnding.TimeUp, result.Ending, work);
            Check.Equal<string?>(null, seen, work);
            Check.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(3), work + " held its request for " + Stopwatch.GetElapsedTime(started));
        }

        long alone = Stopwatch.GetTimestamp();
        Check.Equal("TimeLimit", await Kind("change", 2).ConfigureAwait(false), "a file that stays busy");
        Check.True(Stopwatch.GetElapsedTime(alone) > TimeSpan.FromSeconds(1.9), "The whole limit is still waited for.");
        busyTurns = 1;
        Check.Equal("", await Kind("change", 30).ConfigureAwait(false), "a file that becomes free");
        provider.Read = read;
        provider.Change = static _ => 1;
        provider.Starting = static _ => { };
    }

    private static async Task An_interrupt_is_repeated_until_the_work_ends(
        PretendDatabase provider, AgniDatabase database, DatabaseCommand select, CancellationToken cancellationToken)
    {
        Func<PretendDatabase.Execution, DbDataReader> read = provider.Read;
        SQLitePCL.PretendHandle handle = new();
        provider.Handle = handle;
        provider.Read = _ =>
        {
            SpinWait.SpinUntil(() => handle.Interrupts >= 3, TimeSpan.FromSeconds(5));
            throw new PretendDatabase.Failure("private value", 9);
        };
        Check.Equal("TimeLimit", (await database.WithLimit(1).Read(select, new(), 1).ConfigureAwait(false)).FailureKind);
        int interrupts = handle.Interrupts;
        Check.True(interrupts >= 3, $"A lost interrupt is sent again; {interrupts} arrived.");
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        Check.Equal(interrupts, handle.Interrupts, "interrupts after the work ended");
        provider.Handle = null;
        provider.Read = read;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task Forget(AgniDatabase database)
    {
        AgniDatabase forgotten = (await database.Begin().ConfigureAwait(false)).Database;
        Check.Equal(1L, (await forgotten.Change(Insert, new DatabaseValues().AddInt(6), 1).ConfigureAwait(false)).Changed);
    }

    private static PretendDatabase Install(string engine)
    {
        PretendDatabase provider = new();
        DatabaseDriver.Use(engine, provider);
        return provider;
    }

    private static string Description(string engine) => "{\"kind\":\"" + engine + "\",\"changeRecord\":true,\"commands\":[]}";

    private static async Task<AgniDatabase> Open(string engine)
    {
        DatabaseOpening result = await AgniDatabase.Open(engine, Description(engine)).ConfigureAwait(false);
        Check.True(!result.Failed, result.FailureMessage);
        return result.Database;
    }
}
