using System.Collections;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;
using CheckedProgram = Agni.Semantics.CheckedProgram;
using Agni.Web;
using Agni.Web.Access;

namespace Agni.Cli;

internal static class WebCheckCommand
{
    private const string DatabaseUrl = "DATABASE_URL";

    private const string ReaderPrefix = CoreSettings.Prefix + "read$";

    private sealed record CheckPart(string Subject, IReadOnlyList<string> Problems);

    private sealed class SilentLog : IRequestLog
    {
        public void Write(RequestLogLine line)
        {
        }

        public void Write(RefusedSummaryLine line)
        {
        }
    }

    public static async Task<int> RunAsync(string path, CheckedProgram program, CoreProgram core, WebFacts facts, bool json, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (ProjectTarget.Project?.Project.Database is { Engine: DatabaseEngine.SqlServer } && DatabaseCheckCommand.WithoutCultures)
        {
            return await DatabaseCheckCommand.RunWithCulturesAsync(output, error, stop).ConfigureAwait(false);
        }

        List<CheckPart> parts =
        [
            WebPart(facts.NeedsFiles),
            await CertificatePartAsync(stop).ConfigureAwait(false),
            ListenPart(),
            await ProgramSettingsPartAsync(core, stop).ConfigureAwait(false),
            .. facts.Statics.Count == 0 ? Array.Empty<CheckPart>() : [await StaticPartAsync(path, facts.Statics, stop).ConfigureAwait(false)],
            await DatabasePartAsync(program, stop).ConfigureAwait(false),
            await DotnetPartAsync(stop).ConfigureAwait(false),
        ];
        if (ProgramCommands.InFileOrder(program).Any(static file => file.AccountsLines.Count > 0))
        {
            parts.Add(await LoginPartAsync([.. parts.SelectMany(static part => part.Problems)], stop).ConfigureAwait(false));
        }

        string[] problems = [.. parts.SelectMany(static part => part.Problems)];
        int code = problems.Length == 0 ? ExitCodes.Success : ExitCodes.Failures;
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "web check", path, problems.Length == 0 ? "ready" : "problems", code, [], problems, writer =>
            {
                writer.WriteStartArray("checks");
                foreach (CheckPart part in parts)
                {
                    writer.WriteStartObject();
                    writer.WriteString("subject", part.Subject);
                    writer.WriteBoolean("ok", part.Problems.Count == 0);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }, stop).ConfigureAwait(false);
            return code;
        }

        foreach (CheckPart part in parts)
        {
            await output.WriteLineAsync(((part.Problems.Count == 0 ? "ok      " : "problem ") + part.Subject).AsMemory(), stop).ConfigureAwait(false);
            foreach (string problem in part.Problems)
            {
                await output.WriteLineAsync(("  " + problem).AsMemory(), stop).ConfigureAwait(false);
            }
        }

        string summary = problems.Length == 0
            ? "The installation is ready; nothing was started or changed."
            : problems.Length == 1 ? "1 problem; nothing was started or changed." : problems.Length.ToString(CultureInfo.InvariantCulture) + " problems; nothing was started or changed.";
        await output.WriteLineAsync(summary.AsMemory(), stop).ConfigureAwait(false);
        return code;
    }

    private static string Setting(string name) => Environment.GetEnvironmentVariable(name) ?? string.Empty;

    private static CheckPart WebPart(bool needsFiles) =>
        WebFrameworkFiles.Ready()
            ? ReadWebSettings(needsFiles)
            : new CheckPart("WEB_ settings", ["the WEB_ settings cannot be checked, because the ASP.NET Core run-time is missing"]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CheckPart ReadWebSettings(bool needsFiles)
    {
        WebSettingsReport report = WebSettings.Read(new SilentLog(), [], Setting, needsFiles);
        if (report.Settings is { } settings)
        {
            foreach (WebEndpoint endpoint in settings.Endpoints)
            {
                endpoint.Certificate?.Dispose();
                foreach (X509Certificate2 above in endpoint.Chain)
                {
                    above.Dispose();
                }
            }
        }

        return new CheckPart("WEB_ settings", report.Problems);
    }

    private static async Task<CheckPart> CertificatePartAsync(CancellationToken stop)
    {
        const string subject = "certificate";
        string file = Setting(WebSettingNames.Certificate);
        if (file.Length == 0 || !Path.IsPathFullyQualified(file))
        {
            return new CheckPart(subject, []);
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(file, stop).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new CheckPart(subject, [WebSettingNames.Certificate + ": the file cannot be read"]);
        }

        try
        {
            using X509Certificate2 certificate = X509Certificate2.CreateFromPem(text);
            DateTime now = DateTime.UtcNow;
            string day(DateTime moment) => moment.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return certificate.NotAfter.ToUniversalTime() < now
                ? new CheckPart(subject, [WebSettingNames.Certificate + ": the certificate ran out on " + day(certificate.NotAfter) + "; put a new one in place"])
                : certificate.NotBefore.ToUniversalTime() > now
                    ? new CheckPart(subject, [WebSettingNames.Certificate + ": the certificate is valid only from " + day(certificate.NotBefore)])
                    : new CheckPart(subject, [.. UncoveredNames(certificate)]);
        }
        catch (CryptographicException)
        {
            return new CheckPart(subject, [WebSettingNames.Certificate + ": the file holds no certificate in PEM form"]);
        }
    }

    private static IEnumerable<string> UncoveredNames(X509Certificate2 certificate)
    {
        string written = Setting(WebSettingNames.SiteNames);
        if (written.Length == 0 || Setting(WebSettingNames.TrustedProxies).Length > 0)
        {
            yield break;
        }

        string[] names = written.Split(',');
        for (int at = 0; at < names.Length; at++)
        {
            if (Uri.CheckHostName(names[at]) == UriHostNameType.Dns && !certificate.MatchesHostname(names[at], allowCommonName: false))
            {
                yield return WebSettingNames.Certificate + ": the certificate is not made for " + (names.Length == 1 ? "the name" : "name " + (at + 1).ToString(CultureInfo.InvariantCulture)) + " in " + WebSettingNames.SiteNames;
            }
        }
    }

    private static CheckPart ListenPart()
    {
        const string subject = "listen addresses";
        string written = Setting(WebSettingNames.Listen);
        string[] items = written.Length == 0 ? [WebSettingNames.ThisComputer] : written.Split(',');
        var problems = new List<string>();
        var held = new List<TcpListener>();
        for (int at = 0; at < items.Length; at++)
        {
            if (!IPEndPoint.TryParse(items[at], out IPEndPoint? endpoint) || endpoint.Port == 0 || !items[at].Contains(':', StringComparison.Ordinal))
            {
                continue;
            }

            string which = items.Length == 1 ? "the address" : "address " + (at + 1).ToString(CultureInfo.InvariantCulture);
            try
            {
                var listener = new TcpListener(endpoint);
                held.Add(listener);
                listener.Start();
            }
            catch (SocketException refused)
            {
                problems.Add(WebSettingNames.Listen + ": " + which + " cannot be listened on: " + refused.SocketErrorCode switch
                {
                    SocketError.AddressAlreadyInUse => "another program uses it",
                    SocketError.AddressNotAvailable => "this machine does not have it",
                    SocketError.AccessDenied => "this user may not use it",
                    _ => "the system refused it",
                });
            }
        }

        held.ForEach(static listener => listener.Stop());
        return new CheckPart(subject, problems);
    }

    private static async Task<CheckPart> StaticPartAsync(string path, IReadOnlyList<StaticFacts> lines, CancellationToken stop)
    {
        const string subject = "static files";
        const int most = 10;
        string built = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".", "bin", Path.GetFileNameWithoutExtension(path));
        if (!File.Exists(built + ".dll"))
        {
            return new CheckPart(subject, [subject + ": the program is not built in bin; run agni build"]);
        }

        string folder = built + WebStaticTable.FolderEnd;
        bool linked = new DirectoryInfo(folder).LinkTarget is not null;
        var bad = new List<string>();
        foreach (StaticFileEntry file in lines.SelectMany(static line => line.Files))
        {
            if (linked || !await IsCopyAsync(Path.Combine(folder, file.Hash), file.Hash, stop).ConfigureAwait(false))
            {
                bad.Add(subject + ": the built copy of " + file.Address + " is missing or changed; run agni build");
            }
        }

        return new CheckPart(subject, bad.Count <= most
            ? bad
            : [.. bad.Take(most), subject + ": " + (bad.Count - most).ToString(CultureInfo.InvariantCulture) + " more built copies are missing or changed"]);
    }

    private static async Task<bool> IsCopyAsync(string copy, string hash, CancellationToken stop)
    {
        try
        {
            if (new FileInfo(copy) is not { Exists: true, LinkTarget: null })
            {
                return false;
            }

            var content = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using (content.ConfigureAwait(false))
            {
                return Convert.ToHexStringLower(await SHA256.HashDataAsync(content, stop).ConfigureAwait(false)) == hash;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<CheckPart> ProgramSettingsPartAsync(CoreProgram core, CancellationToken stop)
    {
        const string subject = "program settings";
        var problems = new List<string>();
        foreach (CoreFunction reader in core.Functions.Where(static function => function.Name.StartsWith(ReaderPrefix, StringComparison.Ordinal)).OrderBy(static function => function.Name, StringComparer.Ordinal))
        {
            CoreRunResult result = await CoreInterpreter.CallAsync(core, reader.Name, [], TextWriter.Null, null, stop).ConfigureAwait(false);
            if (result.Value is CoreDataValue { Case: BuiltInTypes.Err } failure)
            {
                problems.AddRange(Texts(failure.Fields).Where(line => !problems.Contains(line, StringComparer.Ordinal)));
            }
            else if (result.Outcome != CoreRunOutcome.Finished)
            {
                problems.Add("the settings record could not be read");
            }
        }

        return new CheckPart(subject, problems);
    }

    private static IEnumerable<string> Texts(IEnumerable<object?> values)
    {
        foreach (object? value in values)
        {
            switch (value)
            {
                case string text:
                    yield return text;
                    break;
                case CoreDataValue data:
                    foreach (string inner in Texts(data.Fields))
                    {
                        yield return inner;
                    }

                    break;
                case IEnumerable items:
                    foreach (string inner in Texts(items.Cast<object?>()))
                    {
                        yield return inner;
                    }

                    break;
            }
        }
    }

    private static async Task<CheckPart> DatabasePartAsync(CheckedProgram program, CancellationToken stop)
    {
        const string subject = "database";
        if (ProjectTarget.Project?.Project.Database is not { } database)
        {
            return new CheckPart(subject + " (none in agni.toml)", []);
        }

        string address = Setting(DatabaseUrl);
        if (address.Length == 0)
        {
            return new CheckPart(subject, [DatabaseUrl + ": missing; it names the database of the program"]);
        }

        string engine = ProjectDatabaseSettings.EngineName(database.Engine);
        OwnerDatabaseStructure? saved = ProjectTarget.DatabaseSettings?.Description?.Structure;
        bool commands = ProgramCommands.InFileOrder(program).Any(static file => file.DatabaseCommands.Count > 0);
        var problems = new List<string>();
        if (ProjectTarget.DatabaseSettings?.Description is null && commands)
        {
            problems.Add("agni.database.json: missing; run agni database check on the program first");
        }

        try
        {
            (DbConnection? connection, DatabaseFailure? failure) = await DatabaseDriver.Connect(engine, address, stop).ConfigureAwait(false);
            await using (connection)
            {
                if (connection is null || failure is not null)
                {
                    problems.Add(DatabaseUrl + ": the database cannot be opened (" + (failure?.Kind ?? "CannotConnect") + ")");
                    return new CheckPart(subject, problems);
                }

                OwnerDatabaseStructure live = await DatabaseTables.ReadAsync(connection, engine, stop).ConfigureAwait(false);
                problems.AddRange(Differences(saved, live, ProgramCommands.InFileOrder(program).SelectMany(static file => file.TableLines).Select(static line => line.Table)));
            }
        }
        catch (Exception exception) when (exception is DbException or IOException or InvalidOperationException or TimeoutException)
        {
            stop.ThrowIfCancellationRequested();
            problems.Add(DatabaseUrl + ": the connection to the database was lost while checking");
        }

        return new CheckPart(subject, problems);
    }

    private static async Task<CheckPart> LoginPartAsync(IReadOnlyList<string> found, CancellationToken stop)
    {
        var problems = new List<string>();
        string key = Setting(WebSettingNames.AccountsKey);
        if (!AccountKey.IsRight(key))
        {
            problems.Add(WebSettingNames.AccountsKey + ": wanted the secret key of the login, 64 hex letters, for example from `openssl rand -hex 32`; "
                + (key.Length == 0 ? "it is missing" : "it has another form"));
        }

        if (ProjectTarget.Project?.Project.Database is { } kind && !found.Any(static problem => problem.StartsWith(DatabaseUrl, StringComparison.Ordinal)))
        {
            try
            {
                await SqlAccessStore.CheckTablesAsync(WebAccountsCommand.KindOf(kind.Engine), Setting(DatabaseUrl), stop).ConfigureAwait(false);
                if (AccountKey.IsRight(key) && !await SqlAccessStore.FitsKeyAsync(WebAccountsCommand.KindOf(kind.Engine), Setting(DatabaseUrl), key, stop).ConfigureAwait(false))
                {
                    problems.Add(WebSettingNames.AccountsKey + ": the people in this database were kept with another secret key; set the key the program had before");
                }
            }
            catch (AccessStorageException missing)
            {
                problems.Add("database: " + missing.Message);
            }
            catch (Exception exception) when (exception is DbException or IOException or InvalidOperationException or TimeoutException)
            {
                stop.ThrowIfCancellationRequested();
                problems.Add(DatabaseUrl + ": the connection to the database was lost while checking the login tables");
            }
        }

        return new CheckPart("login", problems);
    }

    private static IEnumerable<string> Differences(OwnerDatabaseStructure? saved, OwnerDatabaseStructure live, IEnumerable<string> lined)
    {
        OwnerTable? Live(string name) => live.Tables.FirstOrDefault(table => string.Equals(table.Name, name, StringComparison.OrdinalIgnoreCase));
        var named = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (OwnerTable table in saved?.Tables ?? [])
        {
            named.Add(table.Name);
            if (Live(table.Name) is not { } now)
            {
                yield return "database: the table '" + table.Name + "' that agni.database.json saved is missing";
                continue;
            }

            foreach (DescribedColumn column in table.Fields)
            {
                DescribedColumn? found = now.Fields.FirstOrDefault(field => string.Equals(field.Name, column.Name, StringComparison.OrdinalIgnoreCase));
                if (found is null)
                {
                    yield return "database: the table '" + table.Name + "' has no column '" + column.Name + "' any more";
                }
                else if (!string.Equals(found.Type, column.Type, StringComparison.OrdinalIgnoreCase))
                {
                    yield return "database: the column '" + table.Name + "." + column.Name + "' is " + found.Type + " now, but agni.database.json saved " + column.Type;
                }
            }
        }

        foreach (string table in lined.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!named.Contains(table) && Live(table) is null)
            {
                yield return "database: the table '" + table + "' of a table line is missing";
            }
        }
    }

    private static async Task<CheckPart> DotnetPartAsync(CancellationToken stop)
    {
        const string subject = ".NET";
        string? missing = await WebRuntime.MissingAsync(ProjectTarget.Current, SingleFileCommands.CompileRoot(), stop).ConfigureAwait(false);
        return new CheckPart(subject + " " + ProjectTarget.Current.Major.ToString(CultureInfo.InvariantCulture), missing is null ? [] : [missing]);
    }
}
