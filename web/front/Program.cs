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
    private const long Megabyte = 1024 * 1024;
    private static readonly TimeSpan BetweenVisits = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestOrder = TimeSpan.FromSeconds(10);

    private static async Task<int> Main()
    {
        await using Stream input = Console.OpenStandardInput();
        DataChannel? channel;
        try
        {
            channel = DataChannel.Take();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            await Console.Error.WriteLineAsync("Not started: the private connection to the data program is invalid.").ConfigureAwait(false);
            return 1;
        }

        await using (channel)
        {
            return await StartAsync(input, channel is null ? null : channel.OpenAsync, CancellationToken.None).ConfigureAwait(false);
        }
    }

    internal static async Task<int> StartAsync(Stream input, OpenReads? openReads, CancellationToken cancellationToken)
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
        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(static entry => (string)entry.Key, static entry => entry.Value as string ?? "", StringComparer.Ordinal);
        (Settings settings, IReadOnlyList<string> problems) = StartCheck.Check(order, environment);
        using CancellationTokenSource reviewLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reviewLimit.CancelAfter(LongestOrder);
        AddressBook book;
        IReadOnlyList<string> addressProblems;
        try
        {
            (book, addressProblems) = await AddressBook.StartAsync(order, settings, openReads, reviewLimit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (reviewLimit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync("Not started: the website checks took too long.".AsMemory(), cancellationToken).ConfigureAwait(false);
            return 1;
        }

        if (book.Reads is not null)
        {
            order = order with { Site = order.Site with { Addresses = [.. book.All.Where(static a => !ReferenceEquals(a, Vitals.Health))] } };
        }

        (IReadOnlyList<TrapEntry> traps, string? trapProblem) = TrapFile.Read(order.Folder);
        List<string> all = [.. problems, .. addressProblems, .. trapProblem is null ? [] : (string[])[trapProblem]];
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
            People people = new(order.Site.People, traps);
            if (people.TrapProblem is { } collision)
            {
                await RefuseAsync(log, collision).ConfigureAwait(false);
                return 1;
            }

            return await CrashNote.GuardAsync(log, () => RunAsync(order, settings, book, people, log, input, cancellationToken)).ConfigureAwait(false);
        }

        foreach (string problem in all)
        {
            await RefuseAsync(log, problem).ConfigureAwait(false);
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

    private static async Task RefuseAsync(FileEventLog? log, string problem)
    {
        log?.Write(new Happening(Events.StartRefused) { Detail = problem });
        await Console.Error.WriteLineAsync($"Not started: {problem}").ConfigureAwait(false);
    }

    private static async Task<int> RunAsync(StartOrder order, Settings settings, AddressBook book, People people, FileEventLog log, Stream input, CancellationToken cancellationToken)
    {
        CrashNote.Watch(log);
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
                options.Listen(System.Net.IPAddress.Loopback, order.Site.Port, limits.Guard);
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
                    await RefuseAsync(log, string.Create(CultureInfo.InvariantCulture, $"port {order.Site.Port} could not be opened. The system may keep it for special users; choose a port from 1024 to 65535.")).ConfigureAwait(false);
                    return 1;
                }

                string[] doors = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.ToArray() ?? [];
                if (StartCheck.JudgeDoors(doors) is { } unsafeDoor)
                {
                    await RefuseAsync(log, unsafeDoor).ConfigureAwait(false);
                    return 1;
                }

                int port = new Uri(doors[0]).Port;
                pipeline = new Pipeline(settings, book, people, limits, copies, vitals, traps, log, port) { Switches = switches };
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
                OwnVisit visits = new(port, vitals, () => copies.Answers, BetweenVisits);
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
                    await TellOpenAsync(port, [.. order.Site.Addresses, Vitals.Health], people).ConfigureAwait(false);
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

    private static async Task TellOpenAsync(int port, IReadOnlyList<SiteAddress> addresses, People people)
    {
        await Console.Out.WriteLineAsync("Your website is running. Only this computer can open it.").ConfigureAwait(false);
        int width = addresses.Take(MostShown).Select(static address => address.Path.Length).DefaultIfEmpty().Max();
        foreach (SiteAddress address in addresses.Take(MostShown))
        {
            string who = address.Access switch
            {
                SiteAddress.Everybody => "everybody",
                SiteAddress.SignedIn => "signed in",
                _ => "role " + address.Access,
            };
            await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  {address.Method,-6} http://localhost:{port}{address.Path.PadRight(width)}  {who}")).ConfigureAwait(false);
        }

        if (addresses.Count > MostShown)
        {
            await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"  and {addresses.Count - MostShown} more")).ConfigureAwait(false);
        }

        foreach ((string name, string key) in people.Keys)
        {
            await Console.Out.WriteLineAsync($"Key of {name}: {key}").ConfigureAwait(false);
        }

        if (people.Keys.Count > 0)
        {
            await Console.Out.WriteLineAsync("In the security log: " + string.Join(", ", people.Keys.Select(static (one, place) => string.Create(CultureInfo.InvariantCulture, $"{one.Name} is person {place + 1}")))).ConfigureAwait(false);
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
