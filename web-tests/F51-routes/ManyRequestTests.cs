using System.Reflection;
using System.Runtime.InteropServices;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Routes;

internal static class ManyRequestTests
{
    private const int Requests = 600;

    private const int Together = 50;

    private const int Stock = 60;

    private const string Left = "left";

    private const string TooManyAtOnce = "429";

    [Test]
    private static async Task Fifty_requests_at_once_lose_and_half_save_nothing(CancellationToken cancellationToken)
    {
        using LinesKit kit = await LinesKit.OpenAsync("many", new Dictionary<string, string> { ["main.agni"] = RouteCode.Sample("many") }, cancellationToken,
            "create table counter (id integer primary key, amount integer not null)",
            "create table stock (id integer primary key, amount integer not null check (amount >= 0))",
            "insert into counter (id, amount) values (1, 0)",
            "insert into stock (id, amount) values (1, 20), (2, 20), (3, 20)").ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        string program = await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        CopyDriver(Path.GetDirectoryName(program)!);
        var answers = new string[Requests];
        await using (ServedSite site = await ServedSite.StartAsync([program], kit.Folder, cancellationToken, "sqlite:" + kit.Database).ConfigureAwait(false))
        {
            int next = -1;
            await Task.WhenAll(Enumerable.Range(0, Together).Select(async _ =>
            {
                for (int i = Interlocked.Increment(ref next); i < Requests; i = Interlocked.Increment(ref next))
                {
                    while ((answers[i] = await AskAsync(site.Client, i, cancellationToken).ConfigureAwait(false)) == TooManyAtOnce)
                    {
                        await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                    }
                }
            })).ConfigureAwait(false);
            Check.Equal(0, await site.StopAsync(cancellationToken).ConfigureAwait(false), site.Errors);
        }

        string[] Of(int kind) => [.. answers.Where((_, i) => i % 4 == kind)];
        Check.True(Of(0).All(static answer => answer == "200"), "each count is answered: " + string.Join(" ", Of(0).Distinct()));
        Check.Equal(Requests / 4, (int)await NumberAsync(kit, "select amount from counter where id = 1", cancellationToken).ConfigureAwait(false), "the counter");
        Check.True(Of(1).All(static answer => answer is "200" or "409"), "each move is answered: " + string.Join(" ", Of(1).Distinct()));
        Check.Equal(Stock, (int)await NumberAsync(kit, "select sum(amount) from stock", cancellationToken).ConfigureAwait(false), "the stock");
        Check.True(Of(2).All(static answer => answer == "409"), "each failing order is refused: " + string.Join(" ", Of(2).Distinct()));
        Check.Equal(0L, await NumberAsync(kit, "select count(*) from orders where total < 0", cancellationToken).ConfigureAwait(false), "a failing order leaves nothing");
        Check.Equal(0L, await NumberAsync(kit, "select count(*) from orders where (select count(*) from order_line where order_id = orders.id) <> 2", cancellationToken).ConfigureAwait(false), "each order has its lines");
        long orders = await NumberAsync(kit, "select count(*) from orders", cancellationToken).ConfigureAwait(false);
        int saved = Of(3).Count(static answer => answer == "200");
        Check.True(saved + Of(3).Count(static answer => answer == Left) == Requests / 4, "each order is answered or left: " + string.Join(" ", Of(3).Distinct()));
        Check.True(orders >= saved && orders <= Requests / 4, saved + " orders were answered as saved, the database holds " + orders);
        long records = await NumberAsync(kit, "select count(*) from agni_changes", cancellationToken).ConfigureAwait(false);
        Check.Equal((Requests / 4) + (2 * Of(1).Count(static answer => answer == "200")) + (3 * orders), records, "the change records");
    }

    private static async Task<string> AskAsync(HttpClient client, int number, CancellationToken cancellationToken)
    {
        string address = (number % 4) switch
        {
            0 => "/count",
            1 => "/move/" + (1 + (number % 3)) + "/" + (1 + ((number / 4) % 3)),
            2 => "/orders/" + number + "/-1",
            _ => "/orders/" + number + "/5",
        };
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (number % 8 == 3)
        {
            leaving.CancelAfter(TimeSpan.FromMilliseconds(number % 60));
        }

        try
        {
            using HttpResponseMessage answer = await client.PostAsync(new Uri(address, UriKind.Relative), null, leaving.Token).ConfigureAwait(false);
            return ((int)answer.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Left;
        }
    }

    private static Task<long> NumberAsync(LinesKit kit, string question, CancellationToken cancellationToken) => RealSqlite.CountAsync(kit.Database, question, cancellationToken);

    private static void CopyDriver(string folder)
    {
        var files = new List<string> { RealSqlite.Factory.GetType().Assembly.Location };
        foreach (string name in (string[])["SQLitePCLRaw.core", "SQLitePCLRaw.batteries_v2", "SQLitePCLRaw.provider.e_sqlite3"])
        {
            files.Add(Assembly.Load(new AssemblyName(name)).Location);
        }

        var provider = new DirectoryInfo(Path.GetDirectoryName(files[^1])!);
        string version = provider.Parent!.Parent!.Name;
        string packages = provider.Parent.Parent.Parent!.Parent!.FullName;
        string rid = (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-") + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        files.AddRange(Directory.GetFiles(Path.Combine(packages, "sqlitepclraw.lib.e_sqlite3", version, "runtimes", rid, "native")));
        foreach (string file in files)
        {
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), overwrite: true);
        }
    }
}
