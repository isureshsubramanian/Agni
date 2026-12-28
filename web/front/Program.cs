using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AgniWatch;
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
    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan LongestOrder = TimeSpan.FromSeconds(10);

    private static async Task<int> Main()
    {
        await using Stream input = Console.OpenStandardInput();
        byte[] content;
        try
        {
            content = await Frame.ReadAsync(input, Frame.Most, CancellationToken.None).WaitAsync(LongestOrder).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or TimeoutException)
        {
            await Console.Error.WriteLineAsync("The front program is started by an Agni web program, not by hand.").ConfigureAwait(false);
            return 2;
        }

        (StartOrder? order, string wrong) = OrderCheck.Read(content);
        if (order is null)
        {
            await Console.Error.WriteLineAsync($"Not started: {wrong}").ConfigureAwait(false);
            return 1;
        }

        await using FileStream? inUse = PrivateFolder.Use(AppContext.BaseDirectory);
        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(static entry => (string)entry.Key, static entry => entry.Value as string ?? "", StringComparer.Ordinal);
        (Settings settings, IReadOnlyList<string> problems) = StartCheck.Check(order, environment);
        (AddressBook book, IReadOnlyList<string> addressProblems) = AddressBook.Read(order.Site, settings);
        List<string> all = [.. problems, .. addressProblems];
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
            return await RunAsync(order, settings, book, log, input).ConfigureAwait(false);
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
            return new FileEventLog(Path.Combine(root, settings.LogFolder), settings.Version.Length == 0 ? LibraryVersion.Text : settings.Version, new LogLimits(settings.LogDays, settings.LogMegabytes * 1024L * 1024L));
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

    private static async Task<int> RunAsync(StartOrder order, Settings settings, AddressBook book, FileEventLog log, Stream input)
    {
        People people = new(order.Site.People);
        using VisitorLimits limits = new(settings, TimeProvider.System, log);
        CopyPool copies = new(order, log);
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
                    .Subscribe(new BadRequestLog(log, limits), static name => name == BadRequestLog.EventName);
                Pipeline? pipeline = null;
                app.Run(context => (pipeline ?? throw new InvalidOperationException("The website is not open yet.")).HandleAsync(context));
                try
                {
                    await app.StartAsync().ConfigureAwait(false);
                }
                catch (IOException)
                {
                    log.Write(new Happening(Events.StartRefused) { Detail = "the port is in use" });
                    await Console.Error.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Not started: port {order.Site.Port} is in use by another program.")).ConfigureAwait(false);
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
                pipeline = new Pipeline(settings, book, people, limits, copies, log, port);
                using PosixSignalRegistration hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
                {
                    signal.Cancel = true;
                    app.Lifetime.StopApplication();
                });
                _ = StopWithStarterAsync(input, app.Lifetime);
                Task<bool> failed = StopWithCopiesAsync(copies, app.Lifetime);
                if (!await OpenCopiesAsync(copies, settings.Copies, log).ConfigureAwait(false))
                {
                    return 1;
                }

                await Task.WhenAny(copies.Ready, failed).ConfigureAwait(false);
                if (copies.Ready.IsCompleted)
                {
                    log.Write(new Happening(Events.Started) { Detail = "Agni.Web " + LibraryVersion.Text });
                    await TellOpenAsync(port, order.Site.Addresses, people).ConfigureAwait(false);
                }

                await app.WaitForShutdownAsync().ConfigureAwait(false);
                await copies.DisposeAsync().ConfigureAwait(false);
                return await TellStoppedAsync(await failed.ConfigureAwait(false), log).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> OpenCopiesAsync(CopyPool copies, int count, FileEventLog log)
    {
        try
        {
            await copies.OpenAsync(count, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception problem) when (problem is IOException or SocketException or ArgumentException or UnauthorizedAccessException or InvalidDataException)
        {
            log.Write(new Happening(Events.StartRefused) { Detail = $"the private connection could not be opened: {problem.GetType().Name}" });
            await Console.Error.WriteLineAsync("Not started: the private connection in the temporary folder could not be opened. The path of the temporary folder (TMPDIR) must exist, belong to you and be short.").ConfigureAwait(false);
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

    private static async Task StopWithStarterAsync(Stream input, IHostApplicationLifetime lifetime)
    {
        byte[] rest = new byte[1];
        try
        {
            while (await input.ReadAsync(rest).ConfigureAwait(false) > 0)
            {
                continue;
            }
        }
        catch (IOException)
        {
            lifetime.StopApplication();
            return;
        }

        lifetime.StopApplication();
    }
}
