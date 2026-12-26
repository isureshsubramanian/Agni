using System.Data.Common;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Web.Tests.Accounts;

public static class AccountsDriver
{
    public const string Description = "{\"kind\":\"sqlite\",\"changeRecord\":true,\"commands\":[]}";

    public const string Proxy = "127.0.0.1";

    public static async Task ServeAsync(Assembly program, DbProviderFactory factory, string listen, TextWriter said, Stream log, Task stop)
    {
        ArgumentNullException.ThrowIfNull(program);
        DatabaseDriver.Use("sqlite", factory);
        DatabaseOpening opening = await AgniDatabase.Open("sqlite", Description).ConfigureAwait(false);
        if (opening.Failed)
        {
            throw new InvalidOperationException(opening.FailureMessage);
        }

        Type web = program.GetTypes().Single(static type => type.Name == WebSite.EntryName);
        try
        {
            await WebSite.ServeAsync(web, opening.Database, null, requests =>
            {
                WebServerSettings settings = WebSettings.Read(requests, [], name => name switch
                {
                    WebSettingNames.Listen => listen,
                    WebSettingNames.TrustedProxies => Proxy,
                    _ => null,
                }).Settings!;
                settings.Puzzles = new Agni.Web.Access.PuzzleLevels(2, 4, 6);
                return settings;
            }, said, log, stop, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await AgniDatabase.EndTest().ConfigureAwait(false);
        }
    }
}
