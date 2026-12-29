using System.Buffers.Text;
using System.Data.Common;
using System.Security.Cryptography;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed partial class ReviewedAccountService
{
    private const long BrowserLifetimeMs = 30L * 24 * 60 * 60 * 1000;

    private static void AddBrowserCommands(Dictionary<string, string> sql, RowProvider provider)
    {
        bool server = provider == RowProvider.SqlServer;
        sql.Add("browser-prune", "delete from agni_browsers where expires_ms <= @p1 and browser_id in ("
            + (server ? "select top (32)" : "select")
            + " browser_id from agni_browsers where expires_ms <= @p1 order by expires_ms, browser_id"
            + (server ? ")" : " limit 32)"));
        sql.Add("browser-refresh", "update agni_browsers set expires_ms = @p4"
            + " where account_id = @p1 and fingerprint = @p2 and expires_ms > @p3");
        sql.Add("browser-insert", "insert into agni_browsers (account_id, fingerprint, expires_ms) values (@p1, @p2, @p3)");
    }

    private async Task<string> RememberAsync(DbConnection db, DbTransaction tx, long person, string? browser, long now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (person <= 0 || now < 0 || now > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() - BrowserLifetimeMs)
        {
            throw new InvalidDataException("Invalid browser recognition request.");
        }

        async Task<int> ChangeAsync(string name, object[] values, CancellationToken stop)
        {
            await using DbCommand command = Prepare(db, tx, name, values);
            return await command.ExecuteNonQueryAsync(stop).ConfigureAwait(false);
        }

        if (await ChangeAsync("browser-prune", [now], cancellationToken).ConfigureAwait(false) is < 0 or > 32)
        {
            throw new InvalidDataException("Unexpected browser cleanup count.");
        }

        long expires = now + BrowserLifetimeMs;
        if (browser is { Length: 43 } && IsBrowserValue(browser))
        {
            int refreshed = await ChangeAsync("browser-refresh", [person, Digest(browser), now, expires], cancellationToken).ConfigureAwait(false);
            if (refreshed == 1)
            {
                return browser;
            }

            if (refreshed != 0)
            {
                throw new InvalidDataException("Unexpected browser refresh count.");
            }
        }

        byte[] random = RandomNumberGenerator.GetBytes(32);
        string issued;
        try
        {
            issued = Base64Url.EncodeToString(random);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(random);
        }

        if (await ChangeAsync("browser-insert", [person, Digest(issued), expires], cancellationToken).ConfigureAwait(false) != 1
            || await ChangeAsync("notice", [Guid.NewGuid().ToString("N"), person, now, "new-browser"], cancellationToken).ConfigureAwait(false) != 1)
        {
            throw new InvalidDataException("Could not record the new browser and its notice.");
        }

        return issued;
    }

    private static bool IsBrowserValue(string value)
    {
        Span<byte> decoded = stackalloc byte[32];
        try
        {
            return CookieAlphabet.TryDecodeBase64Url(value, decoded, out int written)
                && written == decoded.Length && Base64Url.EncodeToString(decoded) == value;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(decoded);
        }
    }
}
