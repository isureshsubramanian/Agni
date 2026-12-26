using System.Security.Cryptography;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Web.Access;
using CheckedProgram = Agni.Semantics.CheckedProgram;

namespace Agni.Cli;

internal static class WebAccountsCommand
{
    public const string Tables = "tables";

    public const string FirstAccount = "first-account";

    public const string RestartPhone = "restart-phone";

    public const string EmailOption = "--email";

    public static readonly TimeSpan FirstAccountValid = TimeSpan.FromMinutes(30);

    public static bool IsAction(string word) => word is Tables or FirstAccount or RestartPhone;

    public static AccessDatabase KindOf(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Postgres => AccessDatabase.PostgreSql,
        DatabaseEngine.SqlServer => AccessDatabase.SqlServer,
        _ => AccessDatabase.Sqlite,
    };

    public static async Task<int> RunAsync(string action, SingleFileCommands.SourceInput source, string? email, TextWriter output, TextWriter error,
        CancellationToken stop)
    {
        if (ProjectTarget.Project?.Project.Database is not { } database)
        {
            return await FailAsync(error, "agni web " + action + " needs a [database] part with kind in agni.toml.", stop).ConfigureAwait(false);
        }

        AccessDatabase kind = KindOf(database.Engine);
        if (action == Tables)
        {
            await output.WriteAsync(AccessTables.Script(kind).AsMemory(), stop).ConfigureAwait(false);
            await output.FlushAsync(stop).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        if (database.Engine == DatabaseEngine.SqlServer && DatabaseCheckCommand.WithoutCultures)
        {
            return await DatabaseCheckCommand.RunWithCulturesAsync(output, error, stop).ConfigureAwait(false);
        }

        WebFrameworkFiles.Ready();
        if (email is null)
        {
            return await FailAsync(error, "Write agni web " + action + " main.agni --email someone@example.com.", stop, ExitCodes.Usage).ConfigureAwait(false);
        }

        CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, source.Text, stop).ConfigureAwait(false);
        if (program.HasErrors)
        {
            return await FailAsync(error, DiagnosticText.Format([.. program.AllDiagnostics]), stop).ConfigureAwait(false);
        }

        if (ProgramCommands.InFileOrder(program).SelectMany(static file => file.AccountsLines).FirstOrDefault() is not { } line)
        {
            return await FailAsync(error, "The program has no accounts line, so it has no login.", stop).ConfigureAwait(false);
        }

        string address = Environment.GetEnvironmentVariable("DATABASE_URL") ?? string.Empty;
        if (address.Length == 0)
        {
            return await FailAsync(error, "Set DATABASE_URL to the database of the program.", stop).ConfigureAwait(false);
        }

        SqlAccessStore store;
        try
        {
            store = await SqlAccessStore.OpenAsync(kind, address, TimeProvider.System, stop).ConfigureAwait(false);
        }
        catch (AccessStorageException problem)
        {
            return await FailAsync(error, problem.Message, stop).ConfigureAwait(false);
        }

        await using (store.ConfigureAwait(false))
        {
            var login = new AccessLogin(store, TimeProvider.System, RandomNumberGenerator.GetBytes(32));
            string manager = line.Manager.Name;
            if (action == RestartPhone)
            {
                return await RestartPhoneAsync(login, email, manager, output, error, stop).ConfigureAwait(false);
            }

            if (await login.HasActiveHolderAsync(manager, stop).ConfigureAwait(false))
            {
                return await FailAsync(error, "A manager already exists. Managers invite people at POST /account/people/invite. If the first manager has not signed in yet, the same code and password work again at POST /account/invitation/accept; without a sign-in this command works again when that code ends.", stop).ConfigureAwait(false);
            }

            Invitation? invitation = await login.InviteFirstManagerAsync(email, FirstAccountValid, stop).ConfigureAwait(false);
            if (invitation?.Code is not { } code)
            {
                return await FailAsync(error, invitation is { Known: true }
                    ? "This address already has an account. Use another address for the first manager."
                    : "No code was made: the address is not right, or too many codes were made for it in the last 10 minutes.", stop).ConfigureAwait(false);
            }

            await output.WriteLineAsync(("One-time code for the first manager: " + code).AsMemory(), stop).ConfigureAwait(false);
            await output.WriteLineAsync(("It works within 30 minutes, and until the first sign-in again with the same password: send it with a new password to POST /account/invitation/accept. It is not shown again.").AsMemory(), stop).ConfigureAwait(false);
            await output.FlushAsync(stop).ConfigureAwait(false);
            return ExitCodes.Success;
        }
    }

    private static async Task<int> RestartPhoneAsync(AccessLogin login, string email, string manager, TextWriter output, TextWriter error, CancellationToken stop)
    {
        PhoneRestart restart = await login.RestartLastManagerPhoneAsync(email, manager, FirstAccountValid, stop).ConfigureAwait(false);
        if (restart.Code is not { } code)
        {
            return await FailAsync(error, restart.Change switch
            {
                PeopleChange.OtherManager => "Another manager can do it at POST /account/people/restart-phone. This command is only for the last manager.",
                PeopleChange.SlowDown => "No code was made: too many codes were made for this address in the last 10 minutes.",
                _ => "This address is not a manager who has signed in before. Nothing was changed.",
            }, stop).ConfigureAwait(false);
        }

        await output.WriteLineAsync(("One-time code for the new phone of the last manager: " + code).AsMemory(), stop).ConfigureAwait(false);
        await output.WriteLineAsync("Their sessions, old phone and recovery codes no longer work. The code works once, within 30 minutes: send it with their password to POST /account/phone/restart. Give it only to that person. It is not shown again.".AsMemory(), stop).ConfigureAwait(false);
        await output.FlushAsync(stop).ConfigureAwait(false);
        return ExitCodes.Success;
    }

    private static async Task<int> FailAsync(TextWriter error, string message, CancellationToken stop, int code = ExitCodes.Failures)
    {
        await error.WriteLineAsync(message.AsMemory(), stop).ConfigureAwait(false);
        await error.FlushAsync(stop).ConfigureAwait(false);
        return code;
    }
}
