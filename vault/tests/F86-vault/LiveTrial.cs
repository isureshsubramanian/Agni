using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.TestRunner;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Agni.Vault.Tests;

internal static class LiveTrial
{
    private const string Operation = "inventory";
    private const string Entry = "trial/service";

    internal static async Task ServeAsync(CancellationToken cancellationToken)
    {
        using var root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(
            await LineAsync(Console.In, cancellationToken).ConfigureAwait(false)));
        var vault = new Uri(await LineAsync(Console.In, cancellationToken).ConfigureAwait(false));
        var target = new Uri(await LineAsync(Console.In, cancellationToken).ConfigureAwait(false));
        string identity = await LineAsync(Console.In, cancellationToken).ConfigureAwait(false);
        ServiceCheck.Validate(Operation, target, vault, Entry, identity);
        Check.True(vault.IsLoopback && target.IsLoopback, "trial addresses must be local");
        using var check = new ServiceCheck(Operation, target,
            new StashrSource(vault, Entry, identity, TrialServer.Client(root)), TrialServer.Client(root));
        while (await Console.In.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } name)
        {
            bool ready = await check.IsAvailableAsync(name, cancellationToken).ConfigureAwait(false);
            await Console.Out.WriteLineAsync((ready ? "1" : "0").AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<string> LineAsync(TextReader reader, CancellationToken cancellationToken) =>
        await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) ??
            throw new InvalidDataException("Trial channel closed.");

    [Test(FullGate = true)]
    private static async Task IndependentStashr(CancellationToken cancellationToken)
    {
        string? path = Environment.GetEnvironmentVariable("AGNI_TRIAL_STASHR");
        if (string.IsNullOrEmpty(path))
        {
            Check.Skip("Set AGNI_TRIAL_STASHR to a local Stashr.Server executable to run the disposable trial.");
            return;
        }

        Check.True(Path.IsPathFullyQualified(path) && File.Exists(path), "absolute Stashr.Server path");
        await using var server = new TrialServer();
        string identity = await server.StartAsync(path, cancellationToken).ConfigureAwait(false);
        using var certificate = server.Certificate();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen =>
            listen.UseHttps(certificate)));
        await using var app = builder.Build();
        int hits = 0;
        string expected = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        app.MapGet("/ready", (HttpContext context) =>
        {
            Interlocked.Increment(ref hits);
            return context.Request.Headers.Authorization == "Bearer " + Volatile.Read(ref expected)
                && !context.Request.Headers.ContainsKey("X-Vault-Token") ? Results.NoContent() : Results.Unauthorized();
        });
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var target = new Uri(new Uri(app.Urls.Single()), "/ready");
        await server.RotateAsync(expected, cancellationToken).ConfigureAwait(false);

        await RunHostAsync(false, cancellationToken).ConfigureAwait(false);
        await server.AllowAsync(true, cancellationToken).ConfigureAwait(false);
        await RunHostAsync(true, cancellationToken).ConfigureAwait(false);
        await app.StopAsync(cancellationToken).ConfigureAwait(false);

        async Task RunHostAsync(bool restarted, CancellationToken lifetime)
        {
            using var child = StartHost();
            try
            {
                foreach (string setting in new[] { server.Trust, server.Address.AbsoluteUri, target.AbsoluteUri, identity })
                {
                    await child.StandardInput.WriteLineAsync(setting.AsMemory(), lifetime).ConfigureAwait(false);
                }

                async Task VerifyAsync(string name, bool available, int received, string stage, CancellationToken stop)
                {
                    await child.StandardInput.WriteLineAsync(name.AsMemory(), stop).ConfigureAwait(false);
                    string answer = await LineAsync(child.StandardOutput, stop).ConfigureAwait(false);
                    Check.True(answer == (available ? "1" : "0"), stage);
                    Check.Equal(received, Volatile.Read(ref hits), stage);
                }

                if (!restarted)
                {
                    await VerifyAsync("inventry", false, 0, "unapproved", lifetime).ConfigureAwait(false);
                    await VerifyAsync(Operation, true, 1, "original", lifetime).ConfigureAwait(false);
                    Volatile.Write(ref expected, Convert.ToHexString(RandomNumberGenerator.GetBytes(20)));
                    await server.RotateAsync(expected, lifetime).ConfigureAwait(false);
                    await VerifyAsync(Operation, true, 2, "rotation", lifetime).ConfigureAwait(false);
                    await server.AllowAsync(false, lifetime).ConfigureAwait(false);
                    await VerifyAsync(Operation, false, 2, "withdrawn", lifetime).ConfigureAwait(false);
                }
                else
                {
                    await VerifyAsync(Operation, true, 3, "restored", lifetime).ConfigureAwait(false);
                    await server.StopAsync(lifetime).ConfigureAwait(false);
                    await VerifyAsync(Operation, false, 3, "offline", lifetime).ConfigureAwait(false);
                }

                child.StandardInput.Close();
                await child.WaitForExitAsync(lifetime).ConfigureAwait(false);
                Check.Equal(0, child.ExitCode, "private host exited cleanly");
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill();
                    await child.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
    }

    private static Process StartHost()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(LiveTrial).Assembly.Location);
        }

        start.ArgumentList.Add("--trial-host");
        var host = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the private host.");
        host.BeginErrorReadLine();
        return host;
    }
}
