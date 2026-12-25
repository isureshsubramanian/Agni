using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using Agni.Cli;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Web.Tests.Lines;

namespace Agni.Web.Tests.Tools;

internal static class ToolsKit
{
    public static IReadOnlyDictionary<string, string> Parts(string sample, string name)
    {
        using Stream stream = typeof(ToolsKit).Assembly.GetManifestResourceStream("F57/" + sample + ".agni")
            ?? throw new CheckFailedException("The sample " + sample + ".agni is missing.");
        using var reader = new StreamReader(stream);
        string mark = new string('/', 2) + " === ";
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in reader.ReadToEnd().Split(mark).Where(static p => p.Length > 0))
        {
            int end = part.IndexOf('\n', StringComparison.Ordinal);
            string[] head = part[..end].Split(' ');
            if (head[0] == name)
            {
                files[head[1]] = part[(end + 1)..];
            }
        }

        return files.Count == 0 ? throw new CheckFailedException("The sample " + sample + ".agni has no part " + name + ".") : files;
    }

    public static async Task<LinesKit> ShopAsync(string sample, string part, CancellationToken cancellationToken, params string[] rows)
    {
        LinesKit kit = await LinesKit.OpenAsync(sample, Parts(sample, part), cancellationToken, rows).ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        return kit;
    }

    public static async Task<(int Code, string Output, string Error)> CliAsync(string folder, string[] arguments, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        var saved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach ((string name, string? value) in environment ?? new Dictionary<string, string?>())
        {
            saved[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            int code = await AgniCommandLine.RunAsync([.. arguments.Select(argument => argument.EndsWith(".agni", StringComparison.Ordinal) || argument.EndsWith(".json", StringComparison.Ordinal) ? Path.Combine(folder, argument) : argument)],
                output, error, cancellationToken).ConfigureAwait(false);
            return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
        }
        finally
        {
            foreach ((string name, string? value) in saved)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    public static async Task<ServedPages> ServeAsync(LinesKit kit, string programPath, CancellationToken cancellationToken)
    {
        DatabaseDriver.Use("sqlite", RealSqlite.Factory);
        Environment.SetEnvironmentVariable("DATABASE_URL", "sqlite:" + kit.Database);
        DatabaseOpening opening = await AgniDatabase.Open("sqlite", "{\"kind\":\"sqlite\",\"changeRecord\":true,\"commands\":[]}").ConfigureAwait(false);
        Check.True(!opening.Failed, opening.FailureMessage);
        Assembly program = Assembly.LoadFrom(programPath);
        Type entry = program.GetTypes().Single(static type => type.Name == "$web");
        var said = new StringWriter(CultureInfo.InvariantCulture);
        var log = new MemoryStream();
        var stop = new TaskCompletionSource();
        Task serving = WebSite.ServeAsync(entry, opening.Database, null, Here, TextWriter.Synchronized(said), log, stop.Task, cancellationToken);
        while (!said.ToString().Contains("Listening on ", StringComparison.Ordinal) && !serving.IsCompleted)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        Check.True(!serving.IsCompleted, "the server stopped at once: " + said);
        var client = new HttpClient { BaseAddress = new Uri(said.ToString().Trim()["Listening on ".Length..]) };
        return new ServedPages(client, serving, stop, log);
    }

    private static WebServerSettings Here(IRequestLog log) =>
        new() { SiteNames = [WebSettingNames.ThisComputerName], Log = log, Endpoints = [new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0))] };

    internal sealed class ServedPages(HttpClient client, Task serving, TaskCompletionSource stop, MemoryStream log) : IAsyncDisposable
    {
        public async Task<(int Status, string Body)> GetAsync(string path, CancellationToken cancellationToken)
        {
            using HttpResponseMessage answer = await client.GetAsync(new Uri(path, UriKind.Relative), cancellationToken).ConfigureAwait(false);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }

        public string Log => Encoding.UTF8.GetString(log.ToArray());

        public async ValueTask DisposeAsync()
        {
            stop.TrySetResult();
            await serving.ConfigureAwait(false);
            client.Dispose();
        }
    }
}
