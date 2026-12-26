using System.Data;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;
using Agni.Web.Access;
using Agni.Web.Tests.Access;

namespace Agni.Web.Tests.Tables;

internal static partial class TablesTests
{
    private static readonly AccessDatabase[] s_databases = [AccessDatabase.PostgreSql, AccessDatabase.SqlServer, AccessDatabase.Sqlite];
    private static readonly byte[] s_master = RandomNumberGenerator.GetBytes(32);

    [Test]
    private static Task ScriptsHoldEveryTableColumnKeyIndexAndRight(CancellationToken cancellationToken)
    {
        (AccessDatabase Database, string Time, string Grant)[] cases =
        [
            (AccessDatabase.PostgreSql, " bigint", "GRANT SELECT, INSERT, UPDATE, DELETE ON agni_people,"),
            (AccessDatabase.SqlServer, " bigint", "GRANT SELECT, INSERT, UPDATE, DELETE ON agni_people TO"),
            (AccessDatabase.Sqlite, " INTEGER", "-wal and -shm")
        ];
        foreach (var (database, time, grant) in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string script = AccessTables.Script(database);
            string name = database.ToString();
            string[] created = [.. CreatedTables().Matches(script).Select(match => match.Groups[1].Value)];
            Check.True(created.SequenceEqual(AccessTables.Tables.Select(table => table.Name)), name + ": every table must be created, in order.");
            Check.True(created.All(table => table.StartsWith("agni_", StringComparison.Ordinal)), name + ": every table name must start with agni_.");
            foreach (AccessTable table in AccessTables.Tables)
            {
                string body = TableBody(script, table.Name);
                foreach (string column in table.Columns)
                    Check.True(Regex.IsMatch(body, $@"^\s+{column} ", RegexOptions.Multiline), $"{name}: {table.Name}.{column} must be a column.");

                foreach (string column in table.Columns.Where(column => column.EndsWith("_at", StringComparison.Ordinal) || column.EndsWith("_until", StringComparison.Ordinal)))
                    Check.True(body.Contains(column + time, StringComparison.Ordinal), $"{name}: {table.Name}.{column} must hold whole milliseconds.");

                bool child = table.Name is not ("agni_people" or "agni_schema_version" or "agni_slow_down_counters" or "agni_cookie_keys");
                string parent = table.Name == "agni_program_key_rights" ? "agni_program_keys (key_hash)" : "agni_people (person_number)";
                Check.Equal(child, body.Contains("REFERENCES " + parent + " ON DELETE CASCADE", StringComparison.Ordinal),
                    $"{name}: {table.Name} foreign key");
            }

            foreach (var (table, _) in AccessCleanup.Expiring)
                Check.True(script.Contains($"ON {table} (expires_at)", StringComparison.Ordinal), $"{name}: {table} needs an index for clean-up.");

            foreach (string index in new[] { "ON agni_sessions (person_number)", "ON agni_reset_codes (person_number, issued_at)", "ON agni_cookie_keys (created_at)", "UNIQUE (key_id)", "PRIMARY KEY (key_hash, right_name)" })
                Check.True(script.Contains(index, StringComparison.Ordinal), $"{name}: an index is missing: {index}");

            Check.True(script.Contains("agni_people_name UNIQUE (account_name)", StringComparison.Ordinal), name + ": account names must be unique.");
            Check.True(Regex.IsMatch(TableBody(script, "agni_person_roles"), @"customer_number \w+ NULL"), name + ": roles carry an empty customer number.");
            Check.True(Regex.IsMatch(TableBody(script, "agni_sessions"), @"device_key \w+(\(200\))?( COLLATE \w+)? NULL"), name + ": sessions carry an empty device key.");
            Check.True(!script.Contains("json", StringComparison.OrdinalIgnoreCase), name + ": no column may hold JSON.");
            Check.True(script.Contains("INSERT INTO agni_schema_version (version, applied_at)", StringComparison.Ordinal), name + ": the script records its version.");
            Check.True(script.StartsWith("-- Agni login tables for", StringComparison.Ordinal) && script.Contains("-- Printed by: agni web tables", StringComparison.Ordinal),
                name + ": the header names the command that prints it.");
            string rights = AccessTables.Rights(database);
            Check.True(rights.Contains(grant, StringComparison.Ordinal) && !rights.Contains("CREATE", StringComparison.Ordinal) &&
                !rights.Contains("ALTER", StringComparison.Ordinal) && script.Contains(rights.Split('\n')[0], StringComparison.Ordinal),
                name + ": the header states the program's rows-only rights.");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task PublishedScriptsNeverChange(CancellationToken cancellationToken)
    {
        (AccessDatabase Database, string Hash)[] published =
        [
            (AccessDatabase.PostgreSql, "86BF761EEA2ED4C867BD736BFA46F4CF0A11D998DE3B65AC501CC936CF9B99C6"),
            (AccessDatabase.SqlServer, "FC61E1093D7B78D6F0270DD346650E0B5A8F2196131E6AC65F0EA2DFA8BCFD89"),
            (AccessDatabase.Sqlite, "E2F101DD9EC3EDBEBDD51A980EF7B35A87C30E8E0E12BC83635D6BBF0F4107C4")
        ];
        foreach (var (database, hash) in published)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check.Equal(AccessTables.Version, AccessTables.Versions(database).Length);
            Check.Equal(hash, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AccessTables.Versions(database)[0]))));
            string upgrade = AccessTables.UpgradeScript(database, AccessTables.Version);
            Check.True(!upgrade.Contains("CREATE TABLE", StringComparison.Ordinal), database + ": an up-to-date database needs no new tables.");
            Check.True(Throws(() => AccessTables.UpgradeScript(database, AccessTables.Version + 1)), database + ": an unknown version must be refused.");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task StartRefusesTablesThatAreNotReady(CancellationToken cancellationToken)
    {
        (string Name, AccessDatabase Database, string[] Missing, long Version, long ForeignKeys, string? Expected)[] cases =
        [
            ("ready", AccessDatabase.PostgreSql, [], 1, 1, null),
            ("ready with a later column", AccessDatabase.SqlServer, [], 1, 1, null),
            ("no tables", AccessDatabase.PostgreSql, [.. AccessTables.Tables.Select(table => table.Name)], 1, 1, "missing table agni_people"),
            ("one table", AccessDatabase.SqlServer, ["agni_reset_codes"], 1, 1, "missing table agni_reset_codes"),
            ("one column", AccessDatabase.Sqlite, ["agni_sessions.device_key"], 1, 1, "missing column agni_sessions.device_key"),
            ("old version", AccessDatabase.PostgreSql, [], 0, 1, "version 0"),
            ("no foreign keys", AccessDatabase.Sqlite, [], 1, 0, "Foreign Keys=True")
        ];
        foreach (var (name, database, missing, version, foreignKeys, expected) in cases)
        {
            var standIn = new TablesStandIn(database) { Version = version, ForeignKeys = foreignKeys };
            standIn.Missing.UnionWith(missing);
            standIn.Extra.Add(("agni_sessions", "customer_number"));
            string? message = null;
            try
            {
                await using SqlAccessStore store = await standIn.OpenAsync(TimeProvider.System, cancellationToken).ConfigureAwait(false);
            }
            catch (AccessStorageException error)
            {
                message = error.Message;
            }

            Check.Equal(expected is null, message is null, name);
            if (expected is null || message is null)
                continue;

            Check.True(message.Contains(expected, StringComparison.Ordinal), $"{name}: the message must say what is missing: {message}");
            Check.True(foreignKeys == 0 || message.Contains("`agni web tables`", StringComparison.Ordinal), $"{name}: the message must name the command.");
            Check.True(standIn.Commands().All(command => !command.Text.StartsWith("CREATE", StringComparison.Ordinal)), name + ": the program never creates tables.");
        }
    }

    [Test]
    private static async Task EveryCommandCarriesValuesOnlyAsParameters(CancellationToken cancellationToken)
    {
        foreach (AccessDatabase database in s_databases)
        {
            var standIn = new TablesStandIn(database);
            var clock = new LoginClock();
            await using SqlAccessStore store = await standIn.OpenAsync(clock, cancellationToken).ConfigureAwait(false);
            var login = new AccessLogin(store, clock, s_master);
            const string Account = "o'brien@example.com";
            AccountEnrollment? enrolled = await login.EnrollAsync(Account, "correct horse battery", cancellationToken).ConfigureAwait(false);
            Check.Equal(41L, enrolled?.PersonNumber);
            await login.CheckPasswordAsync(Account, "wrong password", IPAddress.Parse("192.0.2.1"), cancellationToken).ConfigureAwait(false);
            await login.IssueResetCodeAsync(Account, cancellationToken).ConfigureAwait(false);
            await login.FinishResetAsync(AccessTokens.Create(), "another password", cancellationToken).ConfigureAwait(false);
            await ((IAccessStore)store).ExecuteAsync(clock, CallEveryStorageStep, cancellationToken).ConfigureAwait(false);
            PretendDatabase.Execution[] commands = standIn.Commands();
            Check.True(commands.Length > 10, database + ": the login steps must reach the database.");
            foreach (PretendDatabase.Execution command in commands)
            {
                Check.True(!command.Text.Contains('\'', StringComparison.Ordinal) && !command.Text.Contains("example", StringComparison.Ordinal) &&
                    !command.Text.Contains("value", StringComparison.Ordinal) &&
                    !HexValue().IsMatch(command.Text), $"{database}: a value is inside the command text: {command.Text}");
                string[] markers = [.. Markers().Matches(command.Text).Select(match => match.Value).Distinct()];
                Check.Equal(command.Values.Length, markers.Length, command.Text);
                Check.True(database == AccessDatabase.PostgreSql
                    ? markers.All(marker => marker.StartsWith('$')) && command.Names.All(string.IsNullOrEmpty)
                    : markers.All(marker => marker.StartsWith('@')) && command.Names.SequenceEqual(markers.OrderBy(marker => int.Parse(marker[2..], System.Globalization.CultureInfo.InvariantCulture))),
                    $"{database}: markers and names must suit the database: {command.Text}");
                Check.True(!command.Text.Contains("SELECT *", StringComparison.Ordinal), database + ": every read names its columns.");
            }

            Check.True(commands.Where(command => command.Text.StartsWith("INSERT INTO agni_sessions", StringComparison.Ordinal) || command.Text.StartsWith("INSERT INTO agni_people", StringComparison.Ordinal))
                .All(command => command.Text.Contains(" (", StringComparison.Ordinal)), database + ": every insert names its columns.");
            string find = commands.First(command => command.Text.Contains("WHERE k.key_hash = ", StringComparison.Ordinal)).Text;
            Check.True(find.Contains("k.revoked_at IS NULL AND k.expires_at > ", StringComparison.Ordinal) && find.Contains("NOT EXISTS (SELECT c.person_number FROM agni_person_roles c", StringComparison.Ordinal),
                database + ": one read finds only a key that is live and whose owner's account is open.");
            Check.True(commands.Any(command => command.Values.OfType<string>().Contains("o'brien@example.com")), database + ": the account name travels as a parameter.");
        }
    }

    private static async ValueTask<bool> CallEveryStorageStep(IAccessTransaction transaction, DateTimeOffset now, CancellationToken token)
    {
        string digest = AccessTokens.Digest(AccessTokens.Create())!;
        var person = new AccessAccount(41, Guid.NewGuid(), "o'brien@example.com", "secret hash value", "sealed phone value", 7, Guid.NewGuid(), Guid.NewGuid());
        var keys = PasswordAttemptKeys.For(person.Name, person.CredentialVersion, IPAddress.Parse("192.0.2.1"));
        await transaction.FindPersonAsync(person.Name, forUpdate: true, token).ConfigureAwait(false);
        await transaction.FindPersonAsync(person.Number, forUpdate: false, token).ConfigureAwait(false);
        await transaction.AddPersonAsync(person, token).ConfigureAwait(false);
        await transaction.UpdatePersonAsync(person, token).ConfigureAwait(false);
        await transaction.ReplaceRecoveryCodesAsync(person.Number, [digest, AccessTokens.Digest(AccessTokens.Create())!], token).ConfigureAwait(false);
        await transaction.HasRecoveryCodeAsync(person.Number, digest, token).ConfigureAwait(false);
        await transaction.RemoveRecoveryCodeAsync(person.Number, digest, token).ConfigureAwait(false);
        await transaction.FindSessionAsync(digest, forUpdate: true, token).ConfigureAwait(false);
        await transaction.AddSessionAsync(new SessionEntry(digest, person.Number, person.Id, now, now, null), now.AddHours(1), token).ConfigureAwait(false);
        await transaction.TouchSessionAsync(digest, now.AddHours(1), token).ConfigureAwait(false);
        await transaction.SetPendingPhoneAsync(digest, new PendingPhone("sealed phone value", person.CredentialVersion, now.AddMinutes(5)), token).ConfigureAwait(false);
        await transaction.SetPendingPhoneAsync(digest, null, token).ConfigureAwait(false);
        await transaction.RemoveSessionAsync(digest, token).ConfigureAwait(false);
        await transaction.RemoveSessionsAsync(person.Number, digest, token).ConfigureAwait(false);
        await transaction.RemoveSessionsAsync(person.Number, null, token).ConfigureAwait(false);
        await transaction.AddChallengeAsync(digest, new LoginChallenge(person.Number, person.ChallengeVersion, keys), now.AddMinutes(5), token).ConfigureAwait(false);
        await transaction.FindChallengeAsync(digest, token).ConfigureAwait(false);
        await transaction.RemoveChallengeAsync(digest, token).ConfigureAwait(false);
        await transaction.FindCounterAsync(keys.Network, token).ConfigureAwait(false);
        await transaction.WriteCounterAsync(keys.Account, new AttemptWindow(3, now), now.AddHours(1), token).ConfigureAwait(false);
        await transaction.RemoveCounterAsync(keys.Network, token).ConfigureAwait(false);
        await transaction.FindCookieKeyAsync(digest[..32], token).ConfigureAwait(false);
        await transaction.FindNewestCookieKeyAsync(token).ConfigureAwait(false);
        await transaction.AddCookieKeyAsync(new CookieSigningKey(digest[..32], now, "sealed key value"), now.AddDays(92), token).ConfigureAwait(false);
        await transaction.AddResetCodeAsync(digest, new PasswordReset(person.Number, person.CredentialVersion, now), now.AddMinutes(10), token).ConfigureAwait(false);
        await transaction.FindResetCodeAsync(digest, forUpdate: true, token).ConfigureAwait(false);
        await transaction.UseResetCodeAsync(digest, token).ConfigureAwait(false);
        var key = new ProgramKeyEntry(Guid.NewGuid(), person.Number, "o'brien feed", now, now.AddDays(1), ["StockFeed", "PriceFeed"]);
        await transaction.AddProgramKeyAsync(digest, key, token).ConfigureAwait(false);
        await transaction.FindProgramKeyAsync(digest, token).ConfigureAwait(false);
        await transaction.FindProgramKeyAsync(key.Id, token).ConfigureAwait(false);
        await transaction.CountProgramKeysAsync(person.Number, token).ConfigureAwait(false);
        await transaction.ListProgramKeysAsync(key.Number, 50, token).ConfigureAwait(false);
        await transaction.CancelProgramKeyAsync(key.Id, token).ConfigureAwait(false);
        await transaction.CancelProgramKeysAsync(person.Number, token).ConfigureAwait(false);
        await transaction.CountResetCodesAsync(person.Number, now.AddMinutes(-10), now.AddMinutes(10), token).ConfigureAwait(false);
        return true;
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }

    private static string TableBody(string script, string table)
    {
        int start = script.IndexOf($"CREATE TABLE {table} (", StringComparison.Ordinal);
        int end = script.IndexOf("\n)", start, StringComparison.Ordinal);
        return script[start..end];
    }

    [GeneratedRegex(@"CREATE TABLE (\w+) \(")]
    private static partial Regex CreatedTables();

    [GeneratedRegex(@"[0-9A-Fa-f]{16,}")]
    private static partial Regex HexValue();

    [GeneratedRegex(@"(\$|@p)[0-9]+")]
    private static partial Regex Markers();
}
