using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace AgniWeb.Front;

internal static class TlsPolicy
{
    public static IReadOnlyList<TlsCipherSuite> Allowed { get; } = Array.AsReadOnly<TlsCipherSuite>(
    [
        TlsCipherSuite.TLS_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
        TlsCipherSuite.TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256,
    ]);

    private static readonly CipherSuitesPolicy? Ciphers = OperatingSystem.IsLinux() ? new(Allowed) : null;

    public static void Listen(ListenOptions listener, CertificateWatch watch)
    {
        listener.Protocols = HttpProtocols.Http1;
        listener.UseHttps(new TlsHandshakeCallbackOptions
        {
            OnConnection = _ => ValueTask.FromResult(ForHandshake(watch)),
        });
    }

    public static void Fill(SslServerAuthenticationOptions options)
    {
        options.EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
        options.ApplicationProtocols = [SslApplicationProtocol.Http11];
        options.EncryptionPolicy = EncryptionPolicy.RequireEncryption;
        options.CipherSuitesPolicy = Ciphers;
        options.AllowRenegotiation = false;
        options.AllowTlsResume = false;
    }

    public static SslClientAuthenticationOptions ForOwnVisit(CertificateWatch watch) => new()
    {
        AllowTlsResume = false,
        CertificateChainPolicy = new X509ChainPolicy
        {
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck,
        },
        RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
            && certificate is X509Certificate2 presented && watch.Current is { } current
            && presented.RawDataMemory.Span.SequenceEqual(current.TargetCertificate.RawDataMemory.Span),
    };

    private static SslServerAuthenticationOptions ForHandshake(CertificateWatch watch)
    {
        SslServerAuthenticationOptions options = new()
        {
            ServerCertificateContext = watch.Current
                ?? throw new AuthenticationException("The HTTPS certificate is unavailable. Replace it with a valid certificate."),
        };
        Fill(options);
        return options;
    }
}
