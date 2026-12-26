using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal sealed class ServedSite : IAsyncDisposable
{
    private const string Listening = "Listening on ";

    private readonly Process _process;
    private readonly StringBuilder _errors = new();
    private readonly List<string> _lines = [];
    private Task _reading = Task.CompletedTask;

    private ServedSite(Process process) => _process = process;

    public Uri Address { get; private set; } = new("about:blank");

    public HttpClient Client { get; } = new() { Timeout = TimeSpan.FromSeconds(30) };

    public string Errors
    {
        get
        {
            lock (_errors)
            {
                return _errors.ToString();
            }
        }
    }

    public static async Task<ServedSite> StartAsync(IReadOnlyList<string> arguments, string folder, CancellationToken cancellationToken, string? database = null)
    {
        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = folder,
        };
        if (OperatingSystem.IsWindows())
        {
            start.CreateNewProcessGroup = true;
        }

        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["WEB_LISTEN"] = FreeAddress();
        start.Environment["TMPDIR"] = folder;
        if (database is not null)
        {
            start.Environment["DATABASE_URL"] = database;
        }

        start.Environment["AGNI_MODEL_A"] = string.Empty;
        start.Environment["AGNI_MODEL_B"] = string.Empty;
        var site = new ServedSite(Process.Start(start) ?? throw new CheckFailedException("The program did not start."));
        site._process.ErrorDataReceived += (_, line) =>
        {
            lock (site._errors)
            {
                site._errors.AppendLine(line.Data);
            }
        };
        site._process.BeginErrorReadLine();
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waiting.CancelAfter(TimeSpan.FromSeconds(120));
        while (await site._process.StandardOutput.ReadLineAsync(waiting.Token).ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(Listening, StringComparison.Ordinal))
            {
                site.Address = new Uri(line[Listening.Length..].Trim());
                site.Client.BaseAddress = site.Address;
                site._reading = site.KeepReadingAsync();
                return site;
            }
        }

        throw new CheckFailedException("The program ended without listening: " + site.Errors);
    }

    public static string FreeAddress()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return probe.LocalEndpoint.ToString()!;
    }

    public async Task<int> StopAsync(CancellationToken cancellationToken, string signalName = "INT")
    {
        if (OperatingSystem.IsWindows())
        {
            ConsoleBreak.Send(_process.Id);
        }
        else
        {
            using Process signal = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-s", signalName, _process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) } })!;
            await signal.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }

        await _process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        await _reading.ConfigureAwait(false);
        _process.WaitForExit();
        return _process.ExitCode;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }

        _process.Dispose();
    }

    private async Task KeepReadingAsync()
    {
        while (await _process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
        {
            _lines.Add(line);
        }
    }
}
