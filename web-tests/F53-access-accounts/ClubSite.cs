using System.Data.Common;
using System.Text.RegularExpressions;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Accounts;

internal sealed partial class ClubSite : IAsyncDisposable
{
    public const string BossEmail = "boss@example.com";

    public const string Password = "long enough password 1";

    private readonly List<Visitor> _visitors = [];

    private ClubSite(AccountsKit kit) => Kit = kit;

    public AccountsKit Kit { get; }

    public static async Task<ClubSite> StartAsync(string name, CancellationToken cancellationToken, string? source = null, params (string Name, string Source)[] modules)
    {
        AccountsKit kit = await AccountsKit.OpenAsync(name, source ?? AccountsKit.Sample("club"), tables: true, cancellationToken, modules: modules).ConfigureAwait(false);
        var site = new ClubSite(kit);
        try
        {
            string described = await kit.DescribeAsync(cancellationToken).ConfigureAwait(false);
            Check.True(described.Length == 0, described);
            string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
            string? problem = await kit.ServeAsync(program, cancellationToken).ConfigureAwait(false);
            Check.True(problem is null, problem ?? string.Empty);
            return site;
        }
        catch
        {
            await site.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Visitor Visitor(string? from = null)
    {
        var visitor = new Visitor(Kit.Address, from);
        _visitors.Add(visitor);
        return visitor;
    }

    public async Task<Person> FirstManagerAsync(CancellationToken cancellationToken)
    {
        (int code, string output, string error) = await Kit.ToolAsync(cancellationToken, "first-account", Kit.Main, "--email", BossEmail).ConfigureAwait(false);
        Check.Equal(0, code, error);
        return await AcceptAsync(BossEmail, CodeIn(output), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Person> AcceptAsync(string email, string code, CancellationToken cancellationToken)
    {
        Visitor visitor = Visitor();
        Reply accepted = await visitor.PostAsync("/account/invitation/accept", global::Agni.Web.Tests.Accounts.Visitor.Json(("code", code), ("password", Password)), cancellationToken).ConfigureAwait(false);
        Check.Equal(200, accepted.Status, accepted.ToString());
        var person = new Person(email, visitor, new Queue<string>(accepted.Texts("recovery_codes")))
        {
            PhoneSecret = System.Text.Json.JsonElement.Parse(accepted.Body).GetProperty("phone_secret").GetString()!,
        };
        Reply signedIn = await SignInAsync(person, cancellationToken).ConfigureAwait(false);
        Check.Equal(200, signedIn.Status, signedIn.ToString());
        return person;
    }

    public async Task<Person> InvitedAsync(Person manager, string email, string? role, CancellationToken cancellationToken)
    {
        string body = role is null ? global::Agni.Web.Tests.Accounts.Visitor.Json(("email", email)) : global::Agni.Web.Tests.Accounts.Visitor.Json(("email", email), ("role", role));
        Reply invited = await manager.Visitor.PostAsync("/account/people/invite", body, cancellationToken).ConfigureAwait(false);
        Check.Equal(202, invited.Status, invited.ToString());
        string message = await MessageAsync(email, "invitation", cancellationToken).ConfigureAwait(false);
        return await AcceptAsync(email, CodeIn(message), cancellationToken).ConfigureAwait(false);
    }

    public static async Task<Reply> SignInAsync(Person person, CancellationToken cancellationToken, string? password = null)
    {
        Reply first = await person.Visitor.PostAsync("/account/sign-in", global::Agni.Web.Tests.Accounts.Visitor.Json(("email", person.Email), ("password", password ?? Password)), cancellationToken).ConfigureAwait(false);
        if (first.Status != 200)
        {
            return first;
        }

        return await person.Visitor.PostAsync("/account/sign-in/code", global::Agni.Web.Tests.Accounts.Visitor.Json(("code", person.Codes.Dequeue())), cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> MessageAsync(string to, string kind, CancellationToken cancellationToken, int skip = 0)
    {
        for (int tries = 0; tries < 300; tries++)
        {
            string[] found = await BodiesAsync(to, kind, cancellationToken).ConfigureAwait(false);
            if (found.Length > skip)
            {
                return found[skip];
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        throw new CheckFailedException("No " + kind + " message came to " + to + ". " + Kit.LogText);
    }

    public async Task<string[]> BodiesAsync(string to, string kind, CancellationToken cancellationToken)
    {
        await using DbConnection connection = RealSqlite.Factory.CreateConnection()!;
        connection.ConnectionString = "Data Source=" + Kit.Database;
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "select body from outbox where to_address = '" + to.Replace("'", "''", StringComparison.Ordinal) + "' and kind = '" + kind + "' order by id";
        var bodies = new List<string>();
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            bodies.Add(reader.GetString(0));
        }

        return [.. bodies];
    }

    public Task<long> CountAsync(string sql, CancellationToken cancellationToken) => RealSqlite.CountAsync(Kit.Database, sql, cancellationToken);

    public static string CodeIn(string text) =>
        LongCode().Match(text) is { Success: true } found ? found.Value : throw new CheckFailedException("No code in: " + text);

    public async ValueTask DisposeAsync()
    {
        foreach (Visitor visitor in _visitors)
        {
            visitor.Dispose();
        }

        await Kit.DisposeAsync().ConfigureAwait(false);
    }

    [GeneratedRegex("[0-9A-Fa-f]{64}")]
    private static partial Regex LongCode();
}

internal sealed record Person(string Email, Visitor Visitor, Queue<string> Codes)
{
    public string PhoneSecret { get; init; } = string.Empty;
}
