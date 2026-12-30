using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using AgniWeb.Front;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgniWeb.Tests.Encryption;

internal static partial class CertificateTests
{
    private const string Name = "own.example";
    private const string Password = "invented-test-password";
    private static readonly UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static async Task<byte[]> WriteLocalhostAsync(string folder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AgniWatch.LogFile.MakeFolder(folder);
        using RSA key = RSA.Create(2048);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 certificate = Make(key, "localhost", "SHA256", now.AddDays(-1), now.AddDays(30));
        await WritePrivateAsync(Path.Combine(folder, "localhost.pem"), Encoding.ASCII.GetBytes(certificate.ExportCertificatePem()), cancellationToken);
        byte[] pem = Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem());
        try
        {
            await WritePrivateAsync(Path.Combine(folder, "localhost.key"), pem, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pem);
        }

        return certificate.RawData;
    }

    private static X509Certificate2 Make(RSA key, string name, string signature, DateTimeOffset start, DateTimeOffset end)
    {
        X500DistinguishedName subject = new("CN=" + name);
        CertificateRequest request = new(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        X509SignatureGenerator signer = signature == "SHA1" ? new ShaOneSigner(key) : X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1);
        using X509Certificate2 publicOnly = request.Create(subject, signer, start, end, RandomNumberGenerator.GetBytes(16));
        return publicOnly.CopyWithPrivateKey(key);
    }

    private static async Task<CertificateFiles> WriteAsync(string folder, X509Certificate2 certificate, RSA key, string format, CancellationToken cancellationToken, X509Certificate2? intermediate = null)
    {
        string place = Path.Combine(folder, "site");
        DirectoryInfo directory = new(place);
        if (!directory.Exists)
        {
            AgniWatch.LogFile.MakeFolder(place);
        }

        string certPath = Path.Combine(place, "cert");
        string keyPath = Path.Combine(place, "key");
        if (format.StartsWith("pfx", StringComparison.Ordinal) || format == "wrong password")
        {
            using X509Certificate2? publicOnly = format == "pfx without key" ? X509CertificateLoader.LoadCertificate(certificate.RawData) : null;
            using RSA? otherKey = format == "pfx with two keys" ? RSA.Create(2048) : null;
            using X509Certificate2? otherLeaf = otherKey is null ? null
                : Make(otherKey, Name, "SHA256", certificate.NotBefore.ToUniversalTime(), certificate.NotAfter.ToUniversalTime());
            X509Certificate2Collection chain = [publicOnly ?? certificate];
            if (otherLeaf is not null)
            {
                chain.Add(otherLeaf);
            }

            using X509Certificate2? issuer = intermediate is null ? null : X509CertificateLoader.LoadCertificate(intermediate.RawData);
            if (issuer is not null)
            {
                chain.Add(issuer);
            }

            await WritePrivateAsync(certPath, chain.Export(X509ContentType.Pkcs12, Password)!, cancellationToken);
            return new(place, "cert", password: format == "wrong password" ? "wrong" : Password);
        }

        string pem = certificate.ExportCertificatePem();
        if (intermediate is not null)
        {
            pem += "\n" + intermediate.ExportCertificatePem();
        }

        await WritePrivateAsync(certPath, Encoding.ASCII.GetBytes(pem), cancellationToken);
        if (format != "no key")
        {
            using RSA other = RSA.Create(2048);
            RSA use = format == "wrong key" ? other : key;
            string path = format == "linked key" ? Path.Combine(place, "real-key") : keyPath;
            await WritePrivateAsync(path, Encoding.ASCII.GetBytes(use.ExportPkcs8PrivateKeyPem()), cancellationToken);
            if (format == "linked key")
            {
                if (OperatingSystem.IsWindows())
                {
                    return new(place, "cert", "../key");
                }

                File.CreateSymbolicLink(keyPath, path);
            }
        }

        if (format == "open key")
        {
            OpenRights(new FileInfo(keyPath));
        }
        else if (format == "open folder")
        {
            OpenRights(directory);
        }

        return new(place, "cert", "key");
    }

    private static void ClearFiles(string folder) => Directory.Delete(Path.Combine(folder, "site"), recursive: true);

    private static async Task WritePrivateAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        await using FileStream file = AgniWatch.LogFile.CreatePrivate(path, new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        });
        await file.WriteAsync(bytes, cancellationToken);
    }

    private static void OpenRights(FileSystemInfo path)
    {
        if (OperatingSystem.IsWindows())
        {
            OpenWindowsRights(path);
        }
        else
        {
            File.SetUnixFileMode(path.FullName, (path is DirectoryInfo ? PrivateFileMode | UnixFileMode.UserExecute : PrivateFileMode) | UnixFileMode.OtherRead);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void OpenWindowsRights(FileSystemInfo path)
    {
        SecurityIdentifier everyone = new(WellKnownSidType.WorldSid, null);
        FileSystemAccessRule rule = new(everyone, FileSystemRights.ReadData, AccessControlType.Allow);
        if (path is DirectoryInfo folder)
        {
            DirectorySecurity rights = folder.GetAccessControl();
            rights.AddAccessRule(rule);
            folder.SetAccessControl(rights);
        }
        else if (path is FileInfo file)
        {
            FileSecurity rights = file.GetAccessControl();
            rights.AddAccessRule(rule);
            file.SetAccessControl(rights);
        }
    }

    private static async Task<WebApplication> OpenAsync(CertificateWatch watch, CancellationToken cancellationToken)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, port => TlsPolicy.Listen(port, watch)));
        WebApplication app = builder.Build();
        app.Run(static context => context.Response.WriteAsync("ok", context.RequestAborted));
        await app.StartAsync(cancellationToken);
        return app;
    }

    private static async Task<Handshake?> ConnectAsync(WebApplication server, SslProtocols protocols, SslApplicationProtocol[] application, CancellationToken cancellationToken, X509Certificate2? root = null, bool weak = false)
    {
        string address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using TcpClient client = new();
        await client.ConnectAsync(IPAddress.Loopback, new Uri(address).Port, cancellationToken);
        await using SslStream tls = new(client.GetStream());
        X509ChainPolicy chain = new() { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck };
        if (root is not null)
        {
            chain.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.CustomTrustStore.Add(root);
        }

        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = Name,
                EnabledSslProtocols = protocols,
                ApplicationProtocols = [.. application],
                AllowTlsResume = false,
                CertificateChainPolicy = chain,
                CipherSuitesPolicy = weak && OperatingSystem.IsLinux() ? new([TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA]) : null,
                RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                    cert is not null && (root is not null ? errors == SslPolicyErrors.None
                        : (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None),
            }, cancellationToken);
        }
        catch (Exception problem) when (problem is AuthenticationException or IOException)
        {
            return null;
        }

        return new(tls.SslProtocol, tls.NegotiatedApplicationProtocol, tls.NegotiatedCipherSuite, tls.RemoteCertificate!.GetCertHashString());
    }

    private sealed record Handshake(SslProtocols Protocol, SslApplicationProtocol Application, TlsCipherSuite Cipher, string Thumbprint);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ShaOneSigner(RSA key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm) =>
            Convert.FromHexString("300D06092A864886F70D0101050500");

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) =>
            key.SignData(data, HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);

        protected override PublicKey BuildPublicKey() => X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1).PublicKey;
    }
}
