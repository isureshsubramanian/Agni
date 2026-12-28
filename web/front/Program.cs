using System.Collections;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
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
    private const string Version = "0.1.0";

    private static readonly TimeSpan LongestStop = TimeSpan.FromSeconds(20);

    private static async Task<int> Main()
    {
        await using Stream input = Console.OpenStandardInput();
        StartOrder order;
        try
        {
            order = JsonSerializer.Deserialize(await Frame.ReadAsync(input, Frame.Most, CancellationToken.None).ConfigureAwait(false), WireJson.Default.StartOrder)
                ?? throw new InvalidDataException("The start order is empty.");
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or JsonException)
        {
            await Console.Error.WriteLineAsync("The front program is started by an Agni web program, not by hand.").ConfigureAwait(false);
            return 2;
        }

        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(static entry => (string)entry.Key, static entry => entry.Value as string ?? "", StringComparer.OrdinalIgnoreCase);
        (Settings settings, IReadOnlyList<string> problems) = StartCheck.Check(order, environment);
        (AddressBook book, IReadOnlyList<string> addressProblems) = AddressBook.Read(order.Site);
        await using FileStream? inUse = PrivateFolder.Use(AppContext.BaseDirectory);
        await using FileEventLog log = new(Path.Combine(order.Folder, settings.LogFolder), Version);
        string[] all = [.. problems, .. addressProblems];
        if (all.Length > 0)
        {
            foreach (string problem in all)
            {
                log.Write(new Happening(Events.StartRefused) { Detail = problem });
                await Console.Error.WriteLineAsync($"Not started: {problem}").ConfigureAwait(false);
            }

            return 1;
        }

        return await RunAsync(order, settings, book, log, input).ConfigureAwait(false);
    }

    private static async Task<int> RunAsync(StartOrder order, Settings settings, AddressBook book, FileEventLog log, Stream input)
    {
        People people = new(order.Site.People);
        VisitorLimits limits = new(settings, TimeProvider.System);
        CopyPool copies = new(order, log);
        await using (copies.ConfigureAwait(false))
        {
            WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.Logging.ClearProviders();
            builder.Services.Configure<HostOptions>(static options => options.ShutdownTimeout = LongestStop);
            builder.WebHost.UseKestrelCore();
            builder.WebHost.ConfigureKestrel(options =>
            {
                RequestCheck.SetUp(options, settings);
                limits.SetUp(options);
                options.Listen(System.Net.IPAddress.Loopback, order.Site.Port);
            });
            WebApplication app = builder.Build();
            await using (app.ConfigureAwait(false))
            {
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

                string at = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.Single() ?? "";
                int port = new Uri(at).Port;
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
                    log.Write(new Happening(Events.Started));
                    await TellOpenAsync(port, people).ConfigureAwait(false);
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
            await Console.Error.WriteLineAsync("Not started: the private connection in the temporary folder could not be opened.").ConfigureAwait(false);
            return false;
        }
    }

    private static async Task TellOpenAsync(int port, People people)
    {
        await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Open at http://localhost:{port} (only on this computer)")).ConfigureAwait(false);
        foreach ((string name, string key) in people.Keys)
        {
            await Console.Out.WriteLineAsync($"Key of {name}: {key}").ConfigureAwait(false);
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
