using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Agni.AccountDemo;

internal static class Program
{
    private const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    private static async Task<int> Main()
    {
        string? folder = Environment.GetEnvironmentVariable("AGNIWEB_HTTPS_FOLDER");
        int port = Port("AGNIWEB_ORIGIN_PORT");
        int api = Port("AGNIWEB_API_PORT");
        if (string.IsNullOrWhiteSpace(folder) || port == 0 || api == 0 || port == api)
        {
            await Console.Error.WriteLineAsync("Set AGNIWEB_HTTPS_FOLDER and distinct AGNIWEB_ORIGIN_PORT and AGNIWEB_API_PORT values from 1024 to 65535.").ConfigureAwait(false);
            return 1;
        }

        try
        {
            using X509Certificate2 certificate = LoadCertificate(folder);
            using HttpClient client = Connect(api, certificate);
            await ServeAsync(port, certificate, client, CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or InvalidOperationException or ArgumentException)
        {
            await Console.Error.WriteLineAsync("The demo could not start. Check the local port and the localhost certificate and key.").ConfigureAwait(false);
            return 1;
        }
    }

    private static int Port(string name) =>
        Environment.GetEnvironmentVariable(name) is string value
        && ushort.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port)
        && port >= 1024 && port.ToString(CultureInfo.InvariantCulture) == value ? port : 0;

    private static X509Certificate2 LoadCertificate(string folder)
    {
        X509Certificate2 certificate = X509Certificate2.CreateFromPemFile(Path.Combine(folder, "localhost.pem"), Path.Combine(folder, "localhost.key"));
        if (!OperatingSystem.IsWindows())
        {
            return certificate;
        }

        using (certificate)
        {
            byte[] data = certificate.Export(X509ContentType.Pkcs12);
            try
            {
                return X509CertificateLoader.LoadPkcs12(data, null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }
    }

    private static HttpClient Connect(int api, X509Certificate2 certificate) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            MaxConnectionsPerServer = 32,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = Protocols,
                AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
                RemoteCertificateValidationCallback = (_, peer, _, errors) =>
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                    && peer is X509Certificate2 actual && actual.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
                    && DateTime.UtcNow >= actual.NotBefore.ToUniversalTime() && DateTime.UtcNow <= actual.NotAfter.ToUniversalTime(),
            },
        })
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttps, "localhost", api).Uri,
            Timeout = TimeSpan.FromSeconds(25),
            MaxResponseContentBufferSize = 256 * 1024,
        };

    private static async Task ServeAsync(int port, X509Certificate2 certificate, HttpClient client, CancellationToken cancellationToken)
    {
        WebApplicationBuilder builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 65536;
            options.Limits.MaxConcurrentConnections = 64;
            options.Listen(IPAddress.Loopback, port, listener =>
            {
                listener.Protocols = HttpProtocols.Http1;
                listener.UseHttps(https =>
                {
                    https.ServerCertificate = certificate;
                    https.SslProtocols = Protocols;
                });
            });
        });
        WebApplication app = builder.Build();
        await using (app.ConfigureAwait(false))
        {
            string host = "localhost:" + port.ToString(CultureInfo.InvariantCulture);
            AccountSite site = new(host, client);
            app.Run(context => site.HandleAsync(context, context.RequestAborted));
            await app.StartAsync(cancellationToken).ConfigureAwait(false);
            await Console.Out.WriteLineAsync($"Sign in at https://{host}/agni-account".AsMemory(), cancellationToken).ConfigureAwait(false);
            await app.WaitForShutdownAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
