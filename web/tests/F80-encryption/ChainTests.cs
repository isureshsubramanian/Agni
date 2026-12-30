using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.TestRunner;
using AgniWeb.Front;

namespace AgniWeb.Tests.Encryption;

internal static partial class CertificateTests
{
    [Test]
    private static async Task The_listener_sends_the_intermediate_from_pem_and_pfx(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        Clock clock = new();
        using RSA rootKey = RSA.Create(2048);
        using RSA issuerKey = RSA.Create(2048);
        using RSA key = RSA.Create(2048);
        string run = Guid.NewGuid().ToString("N");
        using X509Certificate2 root = Issue(rootKey, $"root-{run}.example", clock.Now, null, authority: true);
        using X509Certificate2 issuer = Issue(issuerKey, $"issuer-{run}.example", clock.Now, root, authority: true);
        using X509Certificate2 leaf = Issue(key, Name, clock.Now, issuer, authority: false);
        (string Format, X509Certificate2? Intermediate, bool Accepted)[] rows =
        [
            ("pem", null, false),
            ("pem", issuer, true),
            ("pfx", issuer, true),
        ];
        foreach ((string format, X509Certificate2? intermediate, bool accepted) in rows)
        {
            CertificateFiles files = await WriteAsync(folder.Place, leaf, key, format, cancellationToken, intermediate);
            await using CertificateWatch watch = new(files, Name, clock, _ => { });
            await watch.RefreshAsync(cancellationToken);
            string what = format + (intermediate is null ? " without an intermediate" : " with an intermediate");
            Check.True(watch.Current is not null, what + " loaded");
            Check.Equal(intermediate is null ? 0 : 1, watch.Current!.IntermediateCertificates.Count, what);
            await using var server = await OpenAsync(watch, cancellationToken);
            var found = await ConnectAsync(server, SslProtocols.Tls12, [SslApplicationProtocol.Http11], cancellationToken, root);
            Check.Equal(accepted ? leaf.Thumbprint : null, found?.Thumbprint, what);
            ClearFiles(folder.Place);
        }
    }

    private static X509Certificate2 Issue(RSA key, string name, DateTimeOffset now, X509Certificate2? issuer, bool authority)
    {
        CertificateRequest request = new("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(authority ? X509KeyUsageFlags.KeyCertSign : X509KeyUsageFlags.DigitalSignature, true));
        SubjectAlternativeNameBuilder names = new();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        if (issuer is null)
        {
            return request.CreateSelfSigned(now.AddDays(-1), now.AddDays(50));
        }

        using X509Certificate2 publicOnly = request.Create(issuer, now.AddDays(-1), now.AddDays(40), RandomNumberGenerator.GetBytes(16));
        return publicOnly.CopyWithPrivateKey(key);
    }
}
