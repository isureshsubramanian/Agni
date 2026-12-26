using Agni.TestRunner;
using Agni.Web.Access;

namespace Agni.Web.Tests.Accounts;

internal static class AccountToolTests
{
    [Test]
    private static async Task The_tools_print_the_tables_and_make_one_first_manager_code(CancellationToken cancellationToken)
    {
        await using AccountsKit kit = await AccountsKit.OpenAsync("tools", AccountsKit.Sample("club"), tables: true, cancellationToken).ConfigureAwait(false);
        Check.Equal(string.Empty, await kit.DescribeAsync(cancellationToken).ConfigureAwait(false), "the commands fit");
        string Count() => "select count(*) from sqlite_schema";
        long before = await Lines.RealSqlite.CountAsync(kit.Database, Count(), cancellationToken).ConfigureAwait(false);
        string code = string.Empty;
        (string Name, string[] Arguments, int Exit, string Holds, Func<Task>? Then)[] rows =
        [
            ("the tables are printed for the database kind", ["tables", kit.Main], 0, AccessTables.Script(AccessDatabase.Sqlite), null),
            ("printing changes nothing", ["tables", kit.Main], 0, "agni_people", async () => Check.Equal(before, await Lines.RealSqlite.CountAsync(kit.Database, Count(), cancellationToken).ConfigureAwait(false), "no table was made")),
            ("an unknown action is refused", ["tablez", kit.Main], 2, "Write agni web routes, check, describe, tables, first-account or restart-phone", null),
            ("first-account needs an address", ["first-account", kit.Main], 2, "--email", null),
            ("first-account makes a code", ["first-account", kit.Main, "--email", "boss@example.com"], 0, "One-time code for the first manager: ", null),
            ("the code is valid for 30 minutes", ["first-account", kit.Main, "--email", "boss@example.com"], 0, "within 30 minutes", async () =>
                Check.Equal(1_800_000L, await Lines.RealSqlite.CountAsync(kit.Database, "select max(expires_at - issued_at) from agni_reset_codes", cancellationToken).ConfigureAwait(false), "thirty minutes")),
        ];
        foreach ((string name, string[] arguments, int exit, string holds, Func<Task>? then) in rows)
        {
            (int got, string output, string error) = await kit.ToolAsync(cancellationToken, arguments).ConfigureAwait(false);
            Check.Equal(exit, got, name + ": " + output + error);
            Check.True((output + error).Contains(holds, StringComparison.Ordinal), name + ": " + output + error);
            if (output.Contains("One-time code", StringComparison.Ordinal))
            {
                code = ClubSite.CodeIn(output);
            }

            if (then is not null)
            {
                await then().ConfigureAwait(false);
            }
        }

        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal("The login needs its own secret key: set WEB_ACCOUNTS_KEY", (await kit.ServeAsync(program, cancellationToken, key: "short").ConfigureAwait(false) ?? string.Empty)[..56], "a wrong key stops the start");
        Check.True(await kit.ServeAsync(program, cancellationToken).ConfigureAwait(false) is null, "the server starts");
        using var visitor = new Visitor(kit.Address);
        async Task<string> CodeForAsync(string email)
        {
            (int made, string shown, string problem) = await kit.ToolAsync(cancellationToken, "first-account", kit.Main, "--email", email).ConfigureAwait(false);
            Check.Equal(0, made, email + ": " + problem);
            return ClubSite.CodeIn(shown);
        }

        string rival = await CodeForAsync("rival@example.com").ConfigureAwait(false);
        string late = await CodeForAsync("late@example.com").ConfigureAwait(false);
        Task<Reply> Accept(string with) => visitor.PostAsync("/account/invitation/accept", Visitor.Json(("code", with), ("password", ClubSite.Password)), cancellationToken);
        Reply[] both = await Task.WhenAll(Accept(code), Accept(rival)).ConfigureAwait(false);
        Check.Equal("200, 400", string.Join(", ", both.Select(static reply => reply.Status).Order()), "of two codes at the same moment one makes the first manager: " + both[0] + " " + both[1]);
        Reply after = await Accept(late).ConfigureAwait(false);
        Check.Equal(400, after.Status, "a code made earlier is refused once a manager exists: " + after);
        Check.Equal(1L, await Lines.RealSqlite.CountAsync(kit.Database, "select count(*) from agni_person_roles where role_name = 'Manager'", cancellationToken).ConfigureAwait(false), "one manager");
        await kit.StopAsync().ConfigureAwait(false);
        string? other = await kit.ServeAsync(program, cancellationToken, key: new string('a', 64)).ConfigureAwait(false);
        Check.True(other is not null && other.Contains("WEB_ACCOUNTS_KEY", StringComparison.Ordinal), "another key than before stops the start: " + other);
        (int again, _, string refused) = await kit.ToolAsync(cancellationToken, "first-account", kit.Main, "--email", "other@example.com").ConfigureAwait(false);
        Check.Equal(1, again, "a second first manager is refused");
        Check.True(refused.Contains("A manager already exists", StringComparison.Ordinal), refused);
        await Lines.RealSqlite.RunAsync(kit.Database, cancellationToken, "update agni_reset_codes set issued_at = 0, expires_at = 1").ConfigureAwait(false);
        await CodeForAsync("other@example.com").ConfigureAwait(false);

        await using AccountsKit bare = await AccountsKit.OpenAsync("no-tables", AccountsKit.Sample("club"), tables: false, cancellationToken).ConfigureAwait(false);
        Check.Equal(string.Empty, await bare.DescribeAsync(cancellationToken).ConfigureAwait(false), "the commands fit");
        string? stopped = await bare.ServeAsync(await bare.CompileAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        Check.True(stopped is not null && stopped.Contains("agni web tables", StringComparison.Ordinal), "the server does not start without the tables: " + stopped);
    }
}
