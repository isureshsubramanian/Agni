using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AgniWatch;
using AgniWatch.Live;
using AgniWatch.Switches;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgniWeb.Front;

internal static class Program
{
    private const int MostShown = 20;
    private const string HttpsFolder = "AGNIWEB_HTTPS_FOLDER";
    private const long Megabyte = 1024 * 1024;
    private static readonly TimeSpan BetweenVisits = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestOrder = TimeSpan.FromSeconds(10);

    private static async Task<int> Main()
    {
        await using Stream input = Console.OpenStandardInput();
        DataChannel? channel;
        DataChannel? accounts;
        DataChannel? services;
        try
        {
            channel = DataChannel.Take(requireStop: Environment.GetEnvironmentVariable("AGNIWEB_ACCOUNTS") == "1");
            accounts = DataChannel.Take("AGNIWEB_ACCOUNTS");
            services = DataChannel.Take("AGNIWEB_SERVICES", requireStop: true);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            await Console.Error.WriteLineAsync("Not started: the private connection to the data program is invalid.").ConfigureAwait(false);
            return 1;
        }

        await using (channel)
        await using (accounts)
        await using (services)
        {
            return await StartAsync(input, channel is null ? null : channel.OpenAsync,
                accounts is null ? null : new AccountPort(accounts), services, CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static Task<int> StartAsync(Stream input, OpenReads? openReads, CancellationToken cancellationToken) =>
        StartAsync(input, openReads, null, null, cancellationToken);

    private static async Task<int> StartAsync(Stream input, OpenReads? openReads, AccountPort? accounts, DataChannel? services, CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = await Frame.ReadAsync(input, Frame.Most, cancellationToken).WaitAsync(LongestOrder, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or TimeoutException)
        {
            await Console.Error.WriteLineAsync("The front program is started by an Agni web program, not by hand.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 2;
        }

        (StartOrder? order, string wrong) = OrderCheck.Read(content);
        if (order is null)
        {
            await Console.Error.WriteLineAsync($"Not started: {wrong}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        await using FileStream? inUse = PrivateFolder.Use(AppContext.BaseDirectory);
        string? httpsFolder = Environment.GetEnvironmentVariable(HttpsFolder);
        Environment.SetEnvironmentVariable(HttpsFolder, null);
        string? enabled = Environment.GetEnvironmentVariable("AGNIWEB_ACCOUNTS");
        Environment.SetEnvironmentVariable("AGNIWEB_ACCOUNTS", null);
        if ((enabled is not null || accounts is not null)
            && (enabled != "1" || accounts is null || string.IsNullOrWhiteSpace(httpsFolder)))
        {
            await Console.Error.WriteLineAsync("Not started: accounts require HTTPS and a private account service.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        string? origin = Environment.GetEnvironmentVariable("AGNIWEB_ORIGIN_PORT");
        Environment.SetEnvironmentVariable("AGNIWEB_ORIGIN_PORT", null);
        int? originPort = null;
        if (origin is not null)
        {
            if (accounts is null || !ushort.TryParse(origin, NumberStyles.None, CultureInfo.InvariantCulture, out ushort value)
                || value < 1024 || origin != value.ToString(CultureInfo.InvariantCulture))
            {
                await Console.Error.WriteLineAsync("Not started: the origin port requires HTTPS accounts and a port from 1024 to 65535.".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 1;
            }

            originPort = value;
        }

        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(static entry => (string)entry.Key, static entry => entry.Value as string ?? "", StringComparer.Ordinal);
        (Settings settings, IReadOnlyList<string> problems) = StartCheck.Check(order, environment);
        using CancellationTokenSource reviewLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reviewLimit.CancelAfter(LongestOrder);
        AddressBook book;
        IReadOnlyList<string> addressProblems;
        try
        {
            if (accounts is not null && !await accounts.ReadyAsync(reviewLimit.Token).ConfigureAwait(false))
            {
                await Console.Error.WriteLineAsync("Not started: the account service is unavailable.".AsMemory(), cancellationToken).ConfigureAwait(false);
                return 1;
            }

            (book, addressProblems) = await AddressBook.StartAsync(order, settings, openReads, services, reviewLimit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            await Console.Error.WriteLineAsync("Not started: the private service did not complete startup.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }
        catch (OperationCanceledException) when (reviewLimit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync("Not started: the website checks took too long.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (book.Reads is not null || book.Services is not null)
        {
            order = order with { Site = order.Site with { Addresses = [.. book.All.Where(static a => !ReferenceEquals(a, Vitals.Health))] } };
        }

        (IReadOnlyList<TrapEntry> traps, string? trapProblem) = TrapFile.Read(order.Folder);
        List<string> all = [.. problems, .. addressProblems, .. trapProblem is null ? [] : (string[])[trapProblem]];
        if (accounts is not null && (order.Site.People.Count == 0 || book.All.Any(AccountRoutes.Reserved)))
        {
            all.Add("Accounts need declared people and exclusive use of /agni-account.");
        }

        await using FileEventLog? log = OpenLog(order.Folder, settings);
        if (log is null)
        {
            all.Add("The security log could not be opened safely.");
        }
        else if (!log.CanWrite)
        {
            all.Add(log.Problem);
        }

        if (all.Count == 0 && log is not null)
        {
            People people = new(order.Site.People, traps, passkeysOnly: accounts is not null);
            if (people.TrapProblem is { } collision)
            {
                await RefuseAsync(log, collision, cancellationToken).ConfigureAwait(false);
                return 1;
            }

            return await CrashNote.GuardAsync(log, () => RunAsync(order, settings, book, people, log, input, httpsFolder, accounts, originPort, cancellationToken)).ConfigureAwait(false);
        }

        foreach (string problem in all)
        {
            await RefuseAsync(log, problem, cancellationToken).ConfigureAwait(false);
        }

        return 1;
    }

    private static FileEventLog? OpenLog(string root, Settings settings)
    {
        if (!SettingsText.CanUseLogFolder(root, settings.LogFolder))
        {
            return null;
        }

        try
        {
            return new FileEventLog(Path.Combine(root, settings.LogFolder), VersionOf(settings), new LogLimits(settings.LogDays, settings.LogMegabytes * 1024L * 1024L));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task RefuseAsync(FileEventLog? log, string problem, CancellationToken cancellationToken)
    {
        log?.Write(new Happening(Events.StartRefused) { Detail = problem });
        await Console.Error.WriteLineAsync($"Not started: {problem}".AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task TellCertificateAsync(FileEventLog log, CertificateNotice notice, CancellationToken cancellationToken)
    {
        log.Write(new Happening(notice.Event));
        try
        {
            await Console.Error.WriteLineAsync(notice.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return;
        }
    }

    private static async Task<int> RunAsync(StartOrder order, Settings settings, AddressBook book, People people, FileEventLog log, Stream input, string? httpsFolder, AccountPort? accounts, int? originPort, CancellationToken cancellationToken)
    {
        CrashNote.Watch(log);
        await using CertificateWatch? certificates = httpsFolder is null ? null
            : new(new CertificateFiles(httpsFolder, "localhost.pem", "localhost.key"), "localhost", TimeProvider.System,
                (notice, stop) => TellCertificateAsync(log, notice, stop));
        bool https = certificates is not null;
        if (certificates is not null)
        {
            try
            {
                await certificates.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                await RefuseAsync(log, $"Set {HttpsFolder} to a private folder with a valid localhost.pem certificate for localhost and its matching localhost.key file.", cancellationToken).ConfigureAwait(false);
                return 1;
            }
        }

        await using TrapAlarms traps = new(log);
        await using SwitchWatch switches = new(new SwitchFile(order.Folder, settings.LogFolder), log, Console.Error.WriteLine);
        await switches.StartAsync(cancellationToken).ConfigureAwait(false);
        using VisitorLimits limits = new(settings, TimeProvider.System, log);
        CopyPool copies = new(order, log);
        Vitals vitals = VitalsOf(settings, book, limits, copies, log);
        await using (copies.ConfigureAwait(false))
        {
            AppContext.SetSwitch(RequestCheck.StrictLineEndings, true);
            WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.Logging.ClearProviders();
            builder.Services.Configure<HostOptions>(static options => options.ShutdownTimeout = LongestStop);
            builder.WebHost.UseKestrelCore();
            builder.WebHost.ConfigureKestrel(options =>
            {
                RequestCheck.SetUp(options, settings);
                limits.SetUp(options);
                options.Listen(System.Net.IPAddress.Loopback, order.Site.Port, listener =>
                {
                    limits.Guard(listener);
                    if (certificates is not null)
                    {
                        TlsPolicy.Listen(listener, certificates);
                    }
                });
            });
            WebApplication app = builder.Build();
            await using (app.ConfigureAwait(false))
            {
                using IDisposable badRequests = app.Services.GetRequiredService<DiagnosticListener>()
                    .Subscribe(new BadRequestLog(log, limits, vitals.Meter), static name => name == BadRequestLog.EventName);
                Pipeline? pipeline = null;
                app.Run(context => (pipeline ?? throw new InvalidOperationException("The website is not open yet.")).HandleAsync(context));
                try
                {
                    await app.StartAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    log.Write(new Happening(Events.StartRefused) { Detail = "the port is in use" });
                    await Console.Error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Not started: port {order.Site.Port} is in use by another program.").AsMemory(), cancellationToken).ConfigureAwait(false);
                    return 1;
                }
                catch (SocketException)
                {
                    await RefuseAsync(log, string.Create(CultureInfo.InvariantCulture, $"port {order.Site.Port} could not be opened. The system may keep it for special users; choose a port from 1024 to 65535."), cancellationToken).ConfigureAwait(false);
                    return 1;
                }

                string[] doors = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToArray() ?? [];
                if (StartCheck.JudgeDoors(doors, https) is { } unsafeDoor)
                {
                    await RefuseAsync(log, unsafeDoor, cancellationToken).ConfigureAwait(false);
                    return 1;
                }

                Uri door = new(doors[0]);
                int port = door.Port;
                int browserPort = originPort ?? port;
                pipeline = new Pipeline(settings, book, people, limits, copies, vitals, traps, log, browserPort)
                {
                    Switches = switches,
                    Accounts = accounts is null ? null : new AccountRoutes(accounts, order.Site, browserPort),
                };
                vitals.Meter.Switch = () => switches.Obeyed;
                vitals.Meter.SwitchesRead = () => switches.IsRead;
                vitals.Meter.LogRoom = () => log.HasRoom;
                using PosixSignalRegistration hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
                {
                    signal.Cancel = true;
                    app.Lifetime.StopApplication();
                });
                await using CancellationTokenRegistration stop = cancellationToken.Register(app.Lifetime.StopApplication);
                _ = StopWithStarterAsync(input, app.Lifetime, app.Lifetime.ApplicationStopping);
                Task<bool> failed = StopWithCopiesAsync(copies, app.Lifetime);
                if (!await OpenCopiesAsync(copies, settings.Copies, log, cancellationToken).ConfigureAwait(false))
                {
                    return 1;
                }

                await Task.WhenAny(copies.Ready, failed).ConfigureAwait(false);
                if (!copies.Ready.IsCompleted)
                {
                    await app.WaitForShutdownAsync(CancellationToken.None).ConfigureAwait(false);
                    await copies.DisposeAsync().ConfigureAwait(false);
                    return await TellStoppedAsync(await failed.ConfigureAwait(false), log).ConfigureAwait(false);
                }

                LiveFolder live = new(Path.Combine(order.Folder, settings.LogFolder));
                await AddressNotice.WriteAsync(order, settings, port, Console.Error, cancellationToken).ConfigureAwait(false);
                CrashNote.TellLastRun(log.LastRun, live, log);
                log.Write(new Happening(Events.Started) { Detail = $"Agni.Web {LibraryVersion.Text}, .NET {AgniWatch.Dotnet.DotnetCheck.VersionInside}" });
                await using LiveWriter writer = new(vitals.Meter, live, log, () => vitals.Healthy, TimeProvider.System);
                OwnVisit visits = new(port, vitals, () => copies.Answers, BetweenVisits, certificates, originPort);
                await using (visits.ConfigureAwait(false))
                {
                    await using CancellationTokenRegistration asked = app.Lifetime.ApplicationStopping.Register(() =>
                    {
                        if (!copies.GaveUp.IsCompleted)
                        {
                            log.Write(new Happening(Events.AskedToStop));
                        }

                        writer.TellStopping();
                    });
                    if (accounts is not null)
                    {
                        await Console.Out.WriteLineAsync($"Account API at https://localhost:{port}/agni-account".AsMemory(), cancellationToken).ConfigureAwait(false);
                    }

                    await TellOpenAsync(door, [.. order.Site.Addresses, Vitals.Health], people, cancellationToken).ConfigureAwait(false);
                    await Task.WhenAny(Task.Delay(Timeout.Infinite, app.Lifetime.ApplicationStopping)).ConfigureAwait(false);
                }

                await app.WaitForShutdownAsync(CancellationToken.None).ConfigureAwait(false);
                await copies.DisposeAsync().ConfigureAwait(false);
                return await TellStoppedAsync(await failed.ConfigureAwait(false), log).ConfigureAwait(false);
            }
        }
    }

    private static Vitals VitalsOf(Settings settings, AddressBook book, VisitorLimits limits, CopyPool copies, FileEventLog log)
    {
        MemoryWatch memory = MemoryWatch.OfThisProgram(settings);
        LiveMeter meter = new(book.Names, new LiveTarget(settings.TargetMilliseconds, settings.TargetPercent), VersionOf(settings), TimeProvider.System);
        meter.AddGauge("busy copies", "", () => settings.Copies - copies.Free, () => settings.Copies);
        meter.AddGauge("waiting line", "", () => copies.Waiting, () => copies.MostWaiting);
        meter.AddGauge("requests at once", "", () => limits.PlacesTaken, () => limits.MostPlaces);
        meter.AddGauge("connections", "", () => limits.OpenConnections, () => settings.Connections);
        meter.AddGauge("memory of the front, with waste", "MB", () => memory.Used / Megabyte, () => memory.Most / Megabyte);
        meter.AddGauge("memory of the copies", "MB", () => copies.Memory / Megabyte, static () => 0);
        return new Vitals(meter, memory, log, TimeSpan.FromSeconds(settings.RequestSeconds + 10), TimeProvider.System);
    }

    private static string VersionOf(Settings settings) => settings.Version.Length == 0 ? LibraryVersion.Text : settings.Version;

    private static async Task<bool> OpenCopiesAsync(CopyPool copies, int count, FileEventLog log, CancellationToken cancellationToken)
    {
        try
        {
            await copies.OpenAsync(count, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception problem) when (problem is IOException or SocketException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Write(new Happening(Events.StartRefused) { Detail = $"the private connection could not be opened: {problem.GetType().Name}" });
            await Console.Error.WriteLineAsync("Not started: the private connection in the temporary folder could not be opened. The path of the temporary folder (TMPDIR) must exist, belong to you and be short.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    private static async Task TellOpenAsync(Uri door, IReadOnlyList<SiteAddress> addresses, People people, CancellationToken cancellationToken)
    {
        await Console.Out.WriteLineAsync("Your website is running. Only this computer can open it.".AsMemory(), cancellationToken).ConfigureAwait(false);
        int width = addresses.Take(MostShown).Select(static address => address.Path.Length).DefaultIfEmpty().Max();
        foreach (SiteAddress address in addresses.Take(MostShown))
        {
            string who = address.Access switch
            {
                SiteAddress.Everybody => "everybody",
                SiteAddress.SignedIn => "signed in",
                _ => "role " + address.Access,
            };
            await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  {address.Method,-6} {door.Scheme}://localhost:{door.Port}{address.Path.PadRight(width)}  {who}").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        if (addresses.Count > MostShown)
        {
            await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  and {addresses.Count - MostShown} more").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        foreach ((string name, string key) in people.Keys)
        {
            await Console.Out.WriteLineAsync($"Key of {name}: {key}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        if (people.Keys.Count > 0)
        {
            string names = string.Join(", ", people.Keys.Select(static (one, place) => string.Create(CultureInfo.InvariantCulture, $"{one.Name} is person {place + 1}")));
            await Console.Out.WriteLineAsync($"In the security log: {names}".AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<int> TellStoppedAsync(bool failed, FileEventLog log)
    {
        if (failed)
        {
            log.Write(new Happening(Events.StartRefused) { Detail = "the program ends again and again right after its start" });
            await Console.Error.WriteLineAsync("The website stopped: the program ends again and again right after its start.").ConfigureAwait(false);
        }

        log.Write(new Happening(Events.Stopped));
        return failed ? 1 : 0;
    }

    private static async Task<bool> StopWithCopiesAsync(CopyPool copies, IHostApplicationLifetime lifetime)
    {
        TaskCompletionSource stopping = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using CancellationTokenRegistration registration = lifetime.ApplicationStopping.Register(stopping.SetResult);
        bool failed = await Task.WhenAny(stopping.Task, copies.GaveUp).ConfigureAwait(false) == copies.GaveUp;
        lifetime.StopApplication();
        return failed;
    }

    private static async Task StopWithStarterAsync(Stream input, IHostApplicationLifetime lifetime, CancellationToken cancellationToken)
    {
        byte[] rest = new byte[1];
        try
        {
            while (await input.ReadAsync(rest, cancellationToken).ConfigureAwait(false) > 0)
            {
                continue;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (IOException)
        {
            lifetime.StopApplication();
            return;
        }

        lifetime.StopApplication();
    }
}
