using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.TestRunner;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Tests.Encryption;

internal static partial class CertificateTests
{
    [Test]
    private static async Task Only_safe_certificates_can_start_the_listener(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        Clock clock = new();
        (string What, string Name, int Bits, string Signature, int Starts, int Ends, string Format, bool Accepted)[] rows =
        [
            ("PEM", Name, 2048, "SHA256", -1, 30, "pem", true),
            ("password protected PFX", Name, 2048, "SHA256", -1, 30, "pfx", true),
            ("PFX without a key", Name, 2048, "SHA256", -1, 30, "pfx without key", false),
            ("PFX with two keys", Name, 2048, "SHA256", -1, 30, "pfx with two keys", false),
            ("wrong PFX password", Name, 2048, "SHA256", -1, 30, "wrong password", false),
            ("wrong name", "other.example", 2048, "SHA256", -1, 30, "pem", false),
            ("weak key", Name, 1024, "SHA256", -1, 30, "pem", false),
            ("SHA-1 signature", Name, 2048, "SHA1", -1, 30, "pem", false),
            ("expired", Name, 2048, "SHA256", -2, 0, "pem", false),
            ("not yet valid", Name, 2048, "SHA256", 1, 30, "pem", false),
            ("missing private key", Name, 2048, "SHA256", -1, 30, "no key", false),
            ("mismatched private key", Name, 2048, "SHA256", -1, 30, "wrong key", false),
            ("open key permissions", Name, 2048, "SHA256", -1, 30, "open key", false),
            ("open folder permissions", Name, 2048, "SHA256", -1, 30, "open folder", false),
            ("linked key", Name, 2048, "SHA256", -1, 30, "linked key", false),
        ];
        foreach ((string what, string name, int bits, string signature, int starts, int ends, string format, bool accepted) in rows)
        {
            using RSA key = RSA.Create(bits);
            using var certificate = Make(key, name, signature, clock.Now.AddDays(starts), clock.Now.AddDays(ends));
            CertificateFiles files = await WriteAsync(folder.Place, certificate, key, format, cancellationToken);
            await using CertificateWatch watch = new(files, Name, clock, _ => { });
            await watch.RefreshAsync(cancellationToken);
            Check.Equal(accepted, watch.Current is not null, what);
            ClearFiles(folder.Place);
        }
    }

    [Test]
    private static async Task Reload_keeps_the_last_good_certificate_and_warns_once(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        Clock clock = new();
        using RSA key = RSA.Create(2048);
        using var first = Make(key, Name, "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(40));
        using var second = Make(key, Name, "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(50));
        using var bad = Make(key, "other.example", "SHA256", clock.Now.AddDays(-1), clock.Now.AddDays(60));
        CertificateFiles files = await WriteAsync(folder.Place, first, key, "pem", cancellationToken);
        List<CertificateNotice> notices = [];
        await using CertificateWatch watch = new(files, Name, clock, notices.Add);
        await watch.StartAsync(cancellationToken);
        await using var server = await OpenAsync(watch, cancellationToken);
        RemoteCertificateValidationCallback pin = TlsPolicy.ForOwnVisit(watch).RemoteCertificateValidationCallback!;
        (string What, X509Certificate2 Candidate, string Expected, int Refusals)[] rows =
        [
            ("initial certificate", first, first.Thumbprint, 0),
            ("wrong replacement", bad, first.Thumbprint, 1),
            ("same wrong replacement", bad, first.Thumbprint, 1),
            ("new good certificate", second, second.Thumbprint, 1),
            ("another bad replacement", bad, second.Thumbprint, 2),
        ];
        foreach (var (what, candidate, expected, refusals) in rows)
        {
            await WriteAsync(folder.Place, candidate, key, "pem", cancellationToken);
            await watch.RefreshAsync(cancellationToken);
            var result = await ConnectAsync(server, SslProtocols.Tls12, [SslApplicationProtocol.Http11], cancellationToken);
            Check.Equal(expected, result?.Thumbprint, what);
            Check.Equal(expected == first.Thumbprint, pin(server, first, null, SslPolicyErrors.RemoteCertificateChainErrors), what);
            Check.Equal(expected == second.Thumbprint, pin(server, second, null, SslPolicyErrors.RemoteCertificateChainErrors), what);
            Check.Equal(false, pin(server, bad, null, SslPolicyErrors.None), what);
            Check.Equal(false, pin(server, candidate, null, SslPolicyErrors.RemoteCertificateNameMismatch), what);
            Check.Equal(refusals, notices.Count(one => one.Kind == CertificateEvent.Refused), what);
            Check.Equal(candidate == bad ? Events.CertificateRefused : Events.CertificateRenewed, notices[^1].Event, what);
        }
    }

    [Test]
    private static async Task Expiry_is_reported_once_at_each_threshold_and_each_expired_day(CancellationToken cancellationToken)
    {
        using PrivateFolder folder = PrivateFolder.Create("agni-f80-");
        Clock clock = new();
        DateTimeOffset end = clock.Now.AddDays(15);
        using RSA key = RSA.Create(2048);
        using var certificate = Make(key, Name, "SHA256", clock.Now.AddDays(-1), end);
        CertificateFiles files = await WriteAsync(folder.Place, certificate, key, "pem", cancellationToken);
        List<CertificateNotice> notices = [];
        await using CertificateWatch watch = new(files, Name, clock, notices.Add);
        (int Days, int Count)[] rows = [(15, 0), (14, 1), (14, 1), (13, 1), (7, 2), (3, 3), (1, 4), (0, 5), (0, 5), (-1, 6), (-2, 7)];
        foreach ((int days, int count) in rows)
        {
            clock.Now = end.AddDays(-days);
            await watch.RefreshAsync(cancellationToken);
            int[] warnings = [.. notices.Where(one => one.Kind is CertificateEvent.Expiring or CertificateEvent.Expired).Select(one => one.DaysLeft)];
            Check.Equal(count, warnings.Length, $"days left {days}");
            Check.Equal(days > 14 ? Events.CertificateRenewed : Events.CertificateRenewal, notices[^1].Event);
            if (days is 14 or 7 or 3 or 1 or <= 0)
            {
                Check.Equal(days, warnings[^1]);
            }

            Check.Equal(days > 0, watch.Current is not null, $"handshakes with {days} days left");
            Check.Equal(days > 0, TlsPolicy.ForOwnVisit(watch).RemoteCertificateValidationCallback!(watch, certificate, null, SslPolicyErrors.None), $"own visit with {days} days left");
        }
    }
}
