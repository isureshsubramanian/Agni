using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using Agni.TestRunner;
using AgniWeb.Front;

namespace AgniWeb.Tests.Encryption;

internal static partial class CertificateTests
{
    [Test]
    private static async Task Kestrel_accepts_modern_tls_and_only_http_one(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        Clock clock = new();
        using RSA key = RSA.Create(2048);
        using var certificate = Make(key, Name, "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(30));
        CertificateFiles files = await WriteAsync(folder.Place, certificate, key, "pem", cancellationToken);
        await using CertificateWatch watch = new(files, Name, clock, _ => { });
        await watch.StartAsync(cancellationToken);
        await using var server = await OpenAsync(watch, cancellationToken);
        bool tlsThirteen = !OperatingSystem.IsMacOS() && (!OperatingSystem.IsWindows() || Environment.OSVersion.Version.Build >= 20348);
        SslProtocols best = tlsThirteen ? SslProtocols.Tls13 : SslProtocols.Tls12;
        (string What, SslProtocols Offered, SslApplicationProtocol[] Application, SslProtocols? Expected)[] rows =
        [
            ("TLS 1.3 preferred", SslProtocols.Tls12 | SslProtocols.Tls13, [SslApplicationProtocol.Http11], best),
            ("TLS 1.2 fallback", SslProtocols.Tls12, [SslApplicationProtocol.Http11], SslProtocols.Tls12),
            ("TLS 1.1 only", (SslProtocols)768, [SslApplicationProtocol.Http11], null),
            ("TLS 1.0 only", (SslProtocols)192, [SslApplicationProtocol.Http11], null),
            ("both HTTP versions", SslProtocols.Tls12, [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11], SslProtocols.Tls12),
        ];
        foreach (var (what, offered, application, expected) in rows)
        {
            var found = await ConnectAsync(server, offered, application, cancellationToken);
            Check.Equal(expected, found?.Protocol, what);
            if (found is not null)
            {
                Check.Equal(SslApplicationProtocol.Http11, found.Application, what);
                if (OperatingSystem.IsLinux())
                {
                    Check.True(found.Cipher is TlsCipherSuite.TLS_AES_128_GCM_SHA256 or TlsCipherSuite.TLS_AES_256_GCM_SHA384
                        or TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256 or TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256
                        or TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384 or TlsCipherSuite.TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256, what);
                }

                Check.Equal(certificate.Thumbprint, found.Thumbprint, what);
            }
        }

        SslServerAuthenticationOptions options = new();
        TlsPolicy.Fill(options);
        Check.Equal(SslProtocols.Tls12 | SslProtocols.Tls13, options.EnabledSslProtocols);
        Check.Equal(EncryptionPolicy.RequireEncryption, options.EncryptionPolicy);
        Check.True(!TlsPolicy.Allowed.Contains(TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA), "The configured cipher list rules out a weak cipher.");
        Check.Equal(false, options.AllowTlsResume, "each new handshake uses the current certificate");
        Check.Equal(false, options.AllowRenegotiation, "TLS renegotiation is disabled");
        if (OperatingSystem.IsLinux())
        {
            var weak = await ConnectAsync(server, SslProtocols.Tls12, [SslApplicationProtocol.Http11], cancellationToken, weak: true);
            Check.Equal(null, weak, "a client offering only a weak cipher must be refused");
            Check.True(options.CipherSuitesPolicy is not null, "Linux must apply a cipher allow-list.");
            Check.True(!options.CipherSuitesPolicy!.AllowedCipherSuites.Contains(TlsCipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA), "The weak cipher must be absent.");
        }
    }
}
