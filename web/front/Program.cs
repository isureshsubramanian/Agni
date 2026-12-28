using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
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
    private static async Task<int> Main()
    {
        await using Stream input = Console.OpenStandardInput();
        byte[] content;
        try
        {
            content = await Frame.ReadAsync(input, Frame.Most, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException)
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

        Dictionary<string, string> environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
            .ToDictionary(static entry => (string)entry.Key, static entry => entry.Value as string ?? "", StringComparer.Ordinal);
        (Settings settings, IReadOnlyList<string> problems) = StartCheck.Check(order, environment);
        (AddressBook book, IReadOnlyList<string> addressProblems) = AddressBook.Read(order.Site, settings);
        List<string> all = [.. problems, .. addressProblems];
        await using FileEventLog? log = OpenLog(order.Folder, settings.LogFolder);
        if (log is null)
        {
            all.Add("The security log could not be opened safely.");
        }

        if (all.Count == 0 && log is not null)
        {
            return await RunAsync(order, settings, book, log, input).ConfigureAwait(false);
        }

        foreach (string problem in all)
        {
            await RefuseAsync(log, problem).ConfigureAwait(false);
        }

        if (log is { CanWrite: false })
        {
            await Console.Error.WriteLineAsync("The security log could not be written.").ConfigureAwait(false);
        }

        return 1;
    }

    private static FileEventLog? OpenLog(string root, string folder)
    {
        if (!SettingsText.CanUseLogFolder(root, folder))
        {
            return null;
        }

        try
        {
            return new FileEventLog(Path.Combine(root, folder), LibraryVersion.Text);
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
                    .Subscribe(new BadRequestLog(log), static name => name == BadRequestLog.EventName);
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
                    await RefuseAsync(log, "The loopback listener could not be opened.").ConfigureAwait(false);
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
                copies.Open(settings.Copies);
                log.Write(new Happening(Events.Started));
                await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Open at http://localhost:{port} (only on this computer)")).ConfigureAwait(false);
                foreach ((string name, string key) in people.Keys)
                {
                    await Console.Out.WriteLineAsync($"Key of {name}: {key}").ConfigureAwait(false);
                }

                _ = StopWithStarterAsync(input, app.Lifetime);
                await app.WaitForShutdownAsync().ConfigureAwait(false);
                log.Write(new Happening(Events.Stopped));
                return 0;
            }
        }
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
