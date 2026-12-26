using System.Reflection;
using Agni.Runtime;

namespace Agni.Web.Access;

internal static class AccountSite
{
    public const string KeySetting = WebSettingNames.AccountsKey;

    public const string DatabaseSetting = "DATABASE_URL";

    public static WebAccountsText? Accounts(Type entry) =>
        entry.GetMethod(WebAccountsText.MethodName, BindingFlags.Public | BindingFlags.Static) is { } method
            ? WebAccountsText.Read((string)method.Invoke(null, null)!)
            : null;

    public static IReadOnlyList<WebRoute> Served(IReadOnlyList<WebRoute> routes, WebAccountsText? accounts) =>
        accounts is null ? routes : [.. routes.Where(route => !IsMessage(route, accounts))];

    public static async Task<AccountDoor?> OpenAsync(Type entry, IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, object? database,
        object? settings, WebServerSettings used, Func<string, string> setting, CancellationToken cancellationToken)
    {
        if (Accounts(entry) is not { } accounts)
        {
            return null;
        }

        byte[] key = Key(setting(KeySetting));
        string address = setting(DatabaseSetting);
        if (address.Length == 0)
        {
            throw new AccountsNotReadyException("The login needs the database: set " + DatabaseSetting + ".");
        }

        AccessDatabase kind = accounts.Database switch
        {
            WebAccountsText.Postgres => AccessDatabase.PostgreSql,
            WebAccountsText.SqlServer => AccessDatabase.SqlServer,
            _ => AccessDatabase.Sqlite,
        };
        SqlAccessStore store;
        try
        {
            store = await SqlAccessStore.OpenAsync(kind, address, used.Clock, cancellationToken).ConfigureAwait(false);
        }
        catch (AccessStorageException problem)
        {
            throw new AccountsNotReadyException(problem.Message, problem);
        }

        AccountMessageRoute sender = Sender(entry, routes, accounts, answer, database, settings);
        var work = new AccountWork(sender.SendAsync, used.Log, used.Clock);
        var login = new AccessLogin(store, used.Clock, key, onChange: change => work.Post(AccountMessageTexts.Changed(change))) { Puzzles = used.Puzzles };
        var door = new AccountDoor(login, accounts, work, store, AccountDoor.Rights(routes, used.Files));
        if (!await login.HoldsItsKeyAsync(cancellationToken).ConfigureAwait(false))
        {
            await door.DisposeAsync().ConfigureAwait(false);
            throw new AccountsNotReadyException("The people in this database were kept with another secret key: set " + KeySetting + " to the key the program had before. With a new key every session and every phone code would stop working.");
        }

        return door;
    }

    internal static AccountMessageRoute Sender(Type entry, IReadOnlyList<WebRoute> routes, WebAccountsText accounts, Func<long, WebCall, Task> answer, object? database, object? settings)
    {
        Agni.Runtime.WebRoute message = routes.Select(static route => route.Compiled).OfType<Agni.Runtime.WebRoute>()
            .First(route => route.Function == accounts.MessageFunction || route.Function.EndsWith("." + accounts.MessageFunction, StringComparison.Ordinal));
        return new AccountMessageRoute(message,
            Method(entry, "Read").CreateDelegate<Action<long, WebCall>>(),
            answer,
            Method(entry, "Write").CreateDelegate<Action<long, object?, WebCall>>(),
            database,
            settings);
    }

    private static bool IsMessage(WebRoute route, WebAccountsText accounts) =>
        route.Compiled is { } compiled && (compiled.Function == accounts.MessageFunction || compiled.Function.EndsWith("." + accounts.MessageFunction, StringComparison.Ordinal));

    private static byte[] Key(string text)
    {
        if (!AccountKey.IsRight(text))
        {
            throw new AccountsNotReadyException("The login needs its own secret key: set " + KeySetting + " to 64 hex letters, for example from `openssl rand -hex 32`, and keep it the same between starts.");
        }

        return Convert.FromHexString(text);
    }

    private static MethodInfo Method(Type entry, string name) =>
        entry.GetMethod(name, BindingFlags.Public | BindingFlags.Static) ?? throw new InvalidOperationException("The program has no " + name + " for its routes.");
}
