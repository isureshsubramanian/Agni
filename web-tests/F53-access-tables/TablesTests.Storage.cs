using System.Data;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Web.Access;
using Agni.Web.Tests.Access;

namespace Agni.Web.Tests.Tables;

internal static partial class TablesTests
{
    [Test]
    private static async Task LockingReadsAndIsolationSuitEachDatabase(CancellationToken cancellationToken)
    {
        (AccessDatabase Database, string Locked, IsolationLevel Isolation)[] cases =
        [
            (AccessDatabase.PostgreSql, " FOR UPDATE OF ", IsolationLevel.ReadCommitted),
            (AccessDatabase.SqlServer, " WITH (UPDLOCK, HOLDLOCK, ROWLOCK)", IsolationLevel.ReadCommitted),
            (AccessDatabase.Sqlite, "", IsolationLevel.Serializable)
        ];
        foreach (var (database, locked, isolation) in cases)
        {
            var standIn = new TablesStandIn(database);
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            await ((IAccessStore)store).ExecuteAsync(clock, async (transaction, _, token) =>
            {
                await transaction.FindPersonAsync("someone", forUpdate: true, token).ConfigureAwait(false);
                await transaction.FindCounterAsync("network:key", token).ConfigureAwait(false);
                await transaction.FindChallengeAsync("challenge", token).ConfigureAwait(false);
                await transaction.FindSessionAsync("session", forUpdate: false, token).ConfigureAwait(false);
                await transaction.FindCookieKeyAsync("key", token).ConfigureAwait(false);
                return true;
            }, cancellationToken).ConfigureAwait(false);
            PretendDatabase.Execution[] reads = [.. standIn.Commands().Where(command => command.Transaction is not null)];
            Check.Equal(5, reads.Length);
            Check.True(reads.All(read => read.Transaction!.IsolationLevel == isolation), database + ": the transaction isolation must suit the database.");
            if (locked.Length > 0)
            {
                Check.True(reads.Take(3).All(read => read.Text.Contains(locked, StringComparison.Ordinal)), database + ": rows that decide a step must be locked.");
                Check.True(reads.Skip(3).All(read => !read.Text.Contains(locked, StringComparison.Ordinal)), database + ": plain reads must not lock.");
            }

            Check.True(reads.All(read => !read.Text.Contains("FOR UPDATE", StringComparison.Ordinal) || database == AccessDatabase.PostgreSql), database + ": FOR UPDATE is PostgreSQL only.");
            string[] events = [.. standIn.Pretend.Events];
            Check.True(events.Count(item => item == "commit") == 1 && events.Count(item => item == "begin") == 1, database + ": one step is one transaction.");
        }
    }

    [Test]
    private static async Task RetriesConflictsAFewTimesThenGivesUp(CancellationToken cancellationToken)
    {
        (string Name, AccessDatabase Database, Func<Exception> Failure, int Failures, bool Succeeds, int Begins)[] cases =
        [
            ("PostgreSQL deadlock", AccessDatabase.PostgreSql, () => new PostgresFailure("40P01"), 2, true, 3),
            ("PostgreSQL serialization failure", AccessDatabase.PostgreSql, () => new PostgresFailure("40001"), 1, true, 2),
            ("PostgreSQL insert race", AccessDatabase.PostgreSql, () => new PostgresFailure("23505"), 1, true, 2),
            ("PostgreSQL deadlock every time", AccessDatabase.PostgreSql, () => new PostgresFailure("40P01"), 9, false, 5),
            ("PostgreSQL foreign key", AccessDatabase.PostgreSql, () => new PostgresFailure("23503"), 1, false, 1),
            ("SQL Server deadlock", AccessDatabase.SqlServer, () => new ServerFailure(1205), 4, true, 5),
            ("SQL Server insert race", AccessDatabase.SqlServer, () => new ServerFailure(2627), 1, true, 2),
            ("SQL Server insert race every time", AccessDatabase.SqlServer, () => new ServerFailure(2627), 9, false, 5),
            ("SQL Server foreign key", AccessDatabase.SqlServer, () => new ServerFailure(547), 1, false, 1),
            ("SQLite busy", AccessDatabase.Sqlite, () => new PretendDatabase.Failure("busy", 5), 1, true, 2),
            ("SQLite read only", AccessDatabase.Sqlite, () => new PretendDatabase.Failure("read only", 8), 1, false, 1)
        ];
        foreach (var (name, database, failure, failures, succeeds, begins) in cases)
        {
            var standIn = new TablesStandIn(database) { Failure = failure, FailureCount = failures };
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            bool succeeded;
            string message = "";
            try
            {
                succeeded = await ((IAccessStore)store).ExecuteAsync(clock, async (transaction, now, token) =>
                {
                    await transaction.WriteCounterAsync("account:key", new AttemptWindow(1, now), now.AddHours(1), token).ConfigureAwait(false);
                    return true;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is System.Data.Common.DbException or AccessStorageException)
            {
                succeeded = false;
                message = failure() is ServerFailure { Number: 2627 } ? error.ToString() : "";
            }

            Check.True(!message.Contains("account:key", StringComparison.Ordinal), name + ": the error must not carry the stored value.");

            string[] events = [.. standIn.Pretend.Events];
            Check.Equal(succeeds, succeeded, name + ": " + string.Join(" ", events));
            Check.Equal(begins, events.Count(item => item == "begin"), name + ": attempts");
            Check.Equal(succeeds ? 1 : 0, events.Count(item => item == "commit"), name + ": commits");
            Check.Equal(events.Count(item => item == "open"), events.Count(item => item == "close"), name + ": every connection is closed: " + string.Join(" ", events));
            Check.Equal((long)(begins - 1), store.Retries, name + ": retries");
        }
    }

    [Test]
    private static async Task CleanUpRemovesExpiredRowsInSmallPortions(CancellationToken cancellationToken)
    {
        (AccessDatabase Database, string Portion, string Skip, int Changed, bool More)[] cases =
        [
            (AccessDatabase.PostgreSql, " LIMIT $2", "FOR UPDATE SKIP LOCKED", 3, false),
            (AccessDatabase.SqlServer, "DELETE TOP (@p2)", "WITH (READPAST, ROWLOCK)", 200, true),
            (AccessDatabase.Sqlite, " LIMIT @p2", "", 0, false)
        ];
        foreach (var (database, portion, skip, changed, more) in cases)
        {
            var standIn = new TablesStandIn(database);
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            standIn.ChangedRows = changed;
            CleanupResult result = await store.CleanUpAsync(cancellationToken).ConfigureAwait(false);
            PretendDatabase.Execution[] deletes = [.. standIn.Commands().Where(command => command.Text.StartsWith("DELETE", StringComparison.Ordinal))];
            Check.True(deletes.Select(command => command.Text).SequenceEqual(AccessCleanup.Expiring.Select(table => deletes.First(
                command => command.Text.Contains(" FROM " + table.Table + " ", StringComparison.Ordinal)).Text)), database + ": one portion per table.");
            Check.Equal(AccessCleanup.Expiring.Length, deletes.Length);
            foreach (PretendDatabase.Execution delete in deletes)
            {
                Check.True(delete.Text.Contains(portion, StringComparison.Ordinal) && delete.Text.Contains(skip, StringComparison.Ordinal) &&
                    delete.Text.Contains("expires_at <=", StringComparison.Ordinal), $"{database}: {delete.Text}");
                Check.True(delete.Values.SequenceEqual([clock.GetUtcNow().ToUnixTimeMilliseconds(), (long)AccessCleanup.Portion]), database + ": the time and portion travel as parameters.");
                Check.True(delete.Transaction is null, database + ": each portion is its own short statement.");
            }

            Check.Equal(changed * AccessCleanup.Expiring.Length, result.Removed);
            Check.Equal(more, result.MoreWaiting);
        }

        var copy = new TablesStandIn(AccessDatabase.Sqlite);
        var time = new LoginClock();
        await using SqlAccessStore running = await copy.OpenAsync(time, cancellationToken, background: true).ConfigureAwait(false);
        (TimeSpan Advance, int Rounds)[] steps = [(TimeSpan.Zero, 1), (TimeSpan.FromSeconds(59), 1), (TimeSpan.FromSeconds(1), 2)];
        foreach (var (advance, rounds) in steps)
        {
            time.Advance(advance);
            await ((IAccessStore)running).ExecuteAsync(time, (_, _, _) => ValueTask.FromResult(true), cancellationToken).ConfigureAwait(false);
            int expected = rounds * AccessCleanup.Expiring.Length;
            for (int wait = 0; wait < 100 && CleanupCount(copy) < expected; wait++)
                await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken).ConfigureAwait(false);

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).ConfigureAwait(false);
            Check.Equal(expected, CleanupCount(copy), $"clean-up rounds after {advance}");
        }
    }

    private static int CleanupCount(TablesStandIn standIn) =>
        standIn.Commands().Count(command => command.Text.StartsWith("DELETE", StringComparison.Ordinal) && command.Text.Contains("expires_at <=", StringComparison.Ordinal));

    [Test]
    private static async Task SessionUseIsWrittenRarelyAndEndedSessionsReachEveryCopy(CancellationToken cancellationToken)
    {
        foreach (AccessDatabase database in s_databases)
        {
            var standIn = new TablesStandIn(database);
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            var (stays, leaves, local) = await ((IAccessStore)store).ExecuteAsync(clock, async (transaction, now, token) =>
            {
                await transaction.TouchSessionAsync("touched", now.AddHours(1), token).ConfigureAwait(false);
                return (transaction.WatchSession("stays"), transaction.WatchSession("leaves"), transaction.WatchSession("local"));
            }, cancellationToken).ConfigureAwait(false);
            PretendDatabase.Execution touch = standIn.Commands().Single(command => command.Text.StartsWith("UPDATE agni_sessions", StringComparison.Ordinal));
            long moment = clock.GetUtcNow().ToUnixTimeMilliseconds();
            Check.True(touch.Text.Contains("AND used_at <= ", StringComparison.Ordinal) && touch.Values.Contains(moment - 60_000),
                database + ": the last use is written only when a minute has passed, also across copies.");

            await ((IAccessStore)store).ExecuteAsync(clock, (transaction, _, token) => transaction.RemoveSessionAsync("local", token), cancellationToken).ConfigureAwait(false);
            Check.True(local.IsCancellationRequested && !stays.IsCancellationRequested, database + ": signing out is immediate in the copy that did it.");

            standIn.Alive.Add("stays");
            await store.CheckWatchedSessionsAsync(cancellationToken).ConfigureAwait(false);
            Check.True(leaves.IsCancellationRequested && !stays.IsCancellationRequested, database + ": a session ended by another copy must end here too.");
            PretendDatabase.Execution poll = standIn.Commands().Last();
            Check.True(poll.Text.Contains("expires_at > ", StringComparison.Ordinal) && poll.Values.Contains("stays") && poll.Values.Contains("leaves"),
                database + ": the check asks for the watched sessions only.");
        }

        Check.Equal(TimeSpan.FromSeconds(2), SqlAccessStore.RevocationDelay);
        foreach (AccessDatabase database in s_databases)
        {
            var standIn = new TablesStandIn(database);
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            var watched = await ((IAccessStore)store).ExecuteAsync(clock, (transaction, _, _) =>
                ValueTask.FromResult(transaction.WatchSession("stays")), cancellationToken).ConfigureAwait(false);
            standIn.Alive.Add("stays");
            (string Name, int Seconds, bool Silent, bool Ended)[] steps =
                [("answer", 2, false, false), ("one failure", 2, true, false), ("answer again", 5, false, false), ("silence", 7, true, false), ("long silence", 1, true, true)];
            foreach (var (name, seconds, silent, ended) in steps)
            {
                clock.Advance(TimeSpan.FromSeconds(seconds));
                standIn.Silent = silent;
                await store.ConfirmWatchedSessionsAsync(cancellationToken).ConfigureAwait(false);
                Check.Equal(ended, watched.IsCancellationRequested, $"{database}: {name}");
            }
        }
    }

    [Test]
    private static async Task StepsAtTheSameMomentNeverMissEachOther(CancellationToken cancellationToken)
    {
        long now = new LoginClock().GetUtcNow().ToUnixTimeMilliseconds();
        (string Name, object?[]? Stored, string Written, long Tries)[] counters =
        [
            ("no row yet", null, "INSERT INTO agni_slow_down_counters", 1),
            ("a live row", [3L, now, now + 1000], "UPDATE agni_slow_down_counters", 4),
            ("an expired row", [3L, now - 1000, now - 1], "UPDATE agni_slow_down_counters", 1)
        ];
        foreach (AccessDatabase database in s_databases)
        {
            foreach (var (name, stored, written, tries) in counters)
            {
                var standIn = new TablesStandIn(database) { Counter = stored };
                var clock = new LoginClock();
                await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
                await ((IAccessStore)store).ExecuteAsync(clock, async (transaction, moment, token) =>
                {
                    TimeSpan wait = await AttemptLimit.PerNetwork.WaitAsync(transaction, "network:key", moment, token).ConfigureAwait(false);
                    await AttemptLimit.PerNetwork.CountAsync(transaction, "network:key", moment, token).ConfigureAwait(false);
                    return wait;
                }, cancellationToken).ConfigureAwait(false);
                PretendDatabase.Execution[] steps = [.. standIn.Commands().Where(command => command.Text.Contains("agni_slow_down_counters", StringComparison.Ordinal))];
                Check.Equal(2, steps.Length, $"{database}, {name}: the counter is read once and written once.");
                Check.True(!steps[0].Text.Contains("expires_at >", StringComparison.Ordinal), $"{database}, {name}: an expired row must be locked too.");
                Check.True(steps[1].Text.StartsWith(written, StringComparison.Ordinal) && steps[1].Values.Contains(tries), $"{database}, {name}: {steps[1].Text}");
            }

            var racing = new TablesStandIn(database);
            var time = new LoginClock();
            await using SqlAccessStore sessions = await racing.OpenAsync(time, cancellationToken).ConfigureAwait(false);
            var login = new AccessLogin(sessions, time, s_master);
            var protection = new CookieProtection(new SecretStorage(s_master));
            CookieSigningKey? key = null;
            using var memory = new MemoryAccessStore();
            IssuedCookie cookie = (await ((IAccessStore)memory).ExecuteAsync(time, async (transaction, moment, token) =>
            {
                IssuedCookie? issued = await protection.CreateAsync(transaction, moment, CookieProtection.Session, token).ConfigureAwait(false);
                key = await transaction.FindNewestCookieKeyAsync(token).ConfigureAwait(false);
                return issued;
            }, cancellationToken).ConfigureAwait(false))!;
            racing.CookieKey = [key!.Id, now, key.SealedKey];
            racing.Session = () =>
            {
                ((IAccessStore)sessions).ExecuteAsync(time, (transaction, _, token) => transaction.RemoveSessionAsync(cookie.Digest, token), CancellationToken.None)
                    .AsTask().GetAwaiter().GetResult();
                return [cookie.Digest, 41L, Guid.NewGuid().ToString("N"), now, now, null, null, null];
            };
            AccessSession? found = await login.FindSessionAsync([AccessCookies.SessionName + "=" + cookie.Value], cancellationToken).ConfigureAwait(false);
            Check.True(found is { Revoked.IsCancellationRequested: true }, database + ": a sign-out while the session is read must reach that request.");
        }
    }

    [Test]
    private static async Task PeopleHaveWholeNumberKeysForOwnerColumns(CancellationToken cancellationToken)
    {
        using var fixture = new LoginFixture();
        (string Account, long? Number)[] cases =
            [("first@example.com", 1), ("second@example.com", 2), ("FIRST@example.com", null), ("a\0b@example.com", null), ("a\nb@example.com", null),
                ("a\uD800@example.com", null), ("a\uDC00@example.com", null), (LoginFixture.Account, 3)];
        AccountEnrollment? last = null;
        foreach (var (account, number) in cases)
        {
            AccountEnrollment? enrolled = await fixture.Login.EnrollAsync(account, LoginFixture.Password, cancellationToken).ConfigureAwait(false);
            Check.Equal(number, enrolled?.PersonNumber);
            last = enrolled ?? last;
        }

        string[] cookie = await fixture.SignIn(last!.RecoveryCodes[0], cancellationToken).ConfigureAwait(false);
        AccessSession? session = await fixture.Login.FindSessionAsync(cookie, cancellationToken).ConfigureAwait(false);
        Check.Equal(3L, session?.PersonNumber);
        Check.Equal(last.AccountId, session?.AccountId);
    }
}
