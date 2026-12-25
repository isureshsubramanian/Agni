using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.TestRunner;
using Agni.Web.Tests.Server;
using Agni.Web.Tests.Values;

namespace Agni.Web.Tests.Groundwork;

internal static class WebSettingsTests
{
    private const string Listen = "WEB_LISTEN: wanted the addresses to listen on, such as 127.0.0.1:8080 or [::1]:8443, separated by commas; ";
    private const string Sites = "WEB_SITE_NAMES: wanted the host names of the site, such as shop.example.com,www.shop.example.com; ";
    private const string Certificate = "WEB_CERTIFICATE: wanted the full path of the HTTPS certificate file, in PEM form; ";
    private const string Key = "WEB_CERTIFICATE_KEY: wanted the full path of the key file of that certificate, in PEM form; ";
    private const string Proxies = "WEB_TRUSTED_PROXIES: wanted the exact addresses of the proxies in front of the server, such as 10.0.0.5, separated by commas; ";
    private const string Files = "WEB_FILES: wanted the full path of an existing folder for the files of the server; ";

    [Test]
    private static async Task Web_settings_are_read_strictly_into_the_server_settings(CancellationToken cancellationToken)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("agni-web-settings-");
        try
        {
            string real = folder.CreateSubdirectory("files").FullName;
            string link = Path.Combine(folder.FullName, "link");
            Directory.CreateSymbolicLink(link, real);
            (string certificate, string key) = WritePair(folder.FullName, "one");
            (_, string otherKey) = WritePair(folder.FullName, "two");
            (string chain, string chainKey) = WritePair(folder.FullName, "chain");
            await File.AppendAllTextAsync(chain, "\n" + await File.ReadAllTextAsync(certificate, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            string notProxy = Proxies + "an item is not the address of one computer";
            string outsideHttps = "localhost | https 0.0.0.0:8443 | - | temp";
            (Dictionary<string, string> Given, string Expected)[] rows =
            [
                (new(), "localhost | http 127.0.0.1:8080 | - | temp"),
                (new() { ["WEB_LISTEN"] = "[::1]:8443,127.0.0.1:9000" }, "localhost | http [::1]:8443 http 127.0.0.1:9000 | - | temp"),
                (new() { ["WEB_LISTEN"] = "0.0.0.0:8080", ["WEB_SITE_NAMES"] = "shop.example.com,www.shop.example.com", ["WEB_TRUSTED_PROXIES"] = "10.0.0.5,::1" },
                    "shop.example.com www.shop.example.com | http 0.0.0.0:8080 | 10.0.0.5 ::1 | temp"),
                (new() { ["WEB_LISTEN"] = "0.0.0.0:8443", ["WEB_SITE_NAMES"] = "localhost", ["WEB_CERTIFICATE"] = certificate, ["WEB_CERTIFICATE_KEY"] = key }, outsideHttps),
                (new() { ["WEB_LISTEN"] = "127.0.0.1:8443", ["WEB_CERTIFICATE"] = chain, ["WEB_CERTIFICATE_KEY"] = chainKey }, "localhost | https+1 127.0.0.1:8443 | - | temp"),
                (new() { ["WEB_FILES"] = real }, "localhost | http 127.0.0.1:8080 | - | " + real),
                (new() { ["WEB_LISTEN"] = "0.0.0.0:8080" },
                    Sites + "it is missing, and it is needed because WEB_LISTEN listens outside this computer\n"
                    + Certificate + "it is missing, and it is needed because WEB_LISTEN listens outside this computer without a proxy named in WEB_TRUSTED_PROXIES\n"
                    + Key + "it is missing, and it comes with WEB_CERTIFICATE"),
                (new() { ["WEB_SITE_NAMES"] = "*.example.com" }, Sites + "an item does not fit: a site name is one exact host name, without a wildcard"),
                (new() { ["WEB_SITE_NAMES"] = "Shop.example.com" }, Sites + "an item does not fit: a site name is a host name in small letters, such as shop.example.com"),
                (new() { ["WEB_SITE_NAMES"] = "shop.example.com,,b.example.com" }, Sites + "it has an empty item between commas"),
                (new() { ["WEB_SITE_NAMES"] = "a.example.com,a.example.com" }, Sites + "it names one item twice"),
                (new() { ["WEB_LISTEN"] = "127.0.0.1:8080, [::1]:8080" }, Listen + "it holds a space; write the items separated by commas only"),
                (new() { ["WEB_LISTEN"] = "localhost:8080" }, Listen + "an item is not an exact address and port; a name or a range is not used, and an IPv6 address stands in [ ]"),
                (new() { ["WEB_LISTEN"] = "::1:8080" }, Listen + "an item is not an exact address and port; a name or a range is not used, and an IPv6 address stands in [ ]"),
                (new() { ["WEB_LISTEN"] = "127.0.0.1:080" }, Listen + "an item is not an exact address and port; a name or a range is not used, and an IPv6 address stands in [ ]"),
                (new() { ["WEB_LISTEN"] = "127.1:8080" }, Listen + "an item is not an exact address and port; a name or a range is not used, and an IPv6 address stands in [ ]"),
                (new() { ["WEB_LISTEN"] = "127.0.0.1:8080\n" }, Listen + "it holds a line break"),
                (new() { ["WEB_TRUSTED_PROXIES"] = "10.0.0.0/8" }, Proxies + "an item is a range; name each proxy by its one exact address"),
                (new() { ["WEB_TRUSTED_PROXIES"] = "010.0.0.5" }, Proxies + "an item is not an exact address written in its usual short form"),
                (new() { ["WEB_TRUSTED_PROXIES"] = "::ffff:10.0.0.5" }, Proxies + "an item is an IPv4 address written as IPv6; write it as in 10.0.0.5"),
                (new() { ["WEB_TRUSTED_PROXIES"] = "0.0.0.0" }, notProxy),
                (new() { ["WEB_TRUSTED_PROXIES"] = "::" }, notProxy),
                (new() { ["WEB_LISTEN"] = "0.0.0.0:80", ["WEB_SITE_NAMES"] = "a.example.com", ["WEB_TRUSTED_PROXIES"] = "10.0.0.5/32" }, Proxies + "an item is a range; name each proxy by its one exact address"),
                (new() { ["WEB_CERTIFICATE"] = certificate }, Key + "it is missing, and it comes with WEB_CERTIFICATE"),
                (new() { ["WEB_CERTIFICATE"] = certificate, ["WEB_CERTIFICATE_KEY"] = otherKey },
                    Key + "it cannot be read together with WEB_CERTIFICATE: the files are not PEM, or the key does not fit the certificate"),
                (new() { ["WEB_CERTIFICATE"] = Path.Combine(folder.FullName, "none.pem"), ["WEB_CERTIFICATE_KEY"] = key }, Certificate + "it is not the full path of an existing file"),
                (new() { ["WEB_CERTIFICATE"] = "one.pem", ["WEB_CERTIFICATE_KEY"] = key }, Certificate + "it is not the full path of an existing file"),
                (new() { ["WEB_FILES"] = "upload-here" }, Files + "it is not the full path of an existing folder"),
                (new() { ["WEB_FILES"] = Path.Combine(folder.FullName, "gone") }, Files + "it is not the full path of an existing folder"),
                (new() { ["WEB_FILES"] = link }, Files + "it is a link to another folder; name the real folder"),
                (new() { ["WEB_FILES"] = link + Path.DirectorySeparatorChar }, Files + "it is a link to another folder; name the real folder"),
            ];
            var log = new MemoryLog();
            foreach ((Dictionary<string, string> given, string expected) in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string row = string.Join(" ", given.Select(static pair => pair.Key + "=" + pair.Value));
                WebSettingsReport report = WebSettings.Read(log, [], name => given.GetValueOrDefault(name));
                Check.Equal(expected, report.IsGood ? Shown(report.Settings!) : report.ToString(), row);
                Check.Equal(report.IsGood, report.Settings is not null, row);
                foreach (string value in given.Values.Where(static v => !v.Contains('/', StringComparison.Ordinal) && v.Length > 0))
                {
                    Check.True(report.IsGood || !report.ToString().Contains(value, StringComparison.Ordinal), "the value " + value + " is shown in " + report);
                }

                if (report.Settings is { } settings)
                {
                    Check.Equal(0, settings.Problems().Count, "the server takes " + row);
                    foreach (WebEndpoint endpoint in settings.Endpoints)
                    {
                        endpoint.Certificate?.Dispose();
                    }
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Test]
    private static async Task Web_settings_mistakes_join_the_programs_own_in_one_report(CancellationToken cancellationToken)
    {
        using ValueProgram code = await ValueProgram.Compile("settings_web", CheckedValuesKit.Sample("settings"), cancellationToken).ConfigureAwait(false);
        var log = new MemoryLog();
        try
        {
            SettingsKit.Put(SettingsKit.With((2, "port"), (6, "maybe")));
            IEnumerable<string> own = Lines(code.Call("shop_lines"));
            var web = new Dictionary<string, string> { ["WEB_LISTEN"] = "0.0.0.0:80", ["WEB_TRUSTED_PROXIES"] = "10.0.0.5", ["WEB_FILES"] = "relative" };
            WebSettingsReport report = WebSettings.Read(log, own, name => web.GetValueOrDefault(name));
            Check.Equal(
                "WSX_PORT WSX_DEBUG WEB_SITE_NAMES WEB_FILES",
                string.Join(" ", report.Problems.Select(static line => line[..line.IndexOf(':', StringComparison.Ordinal)])),
                report.ToString());
            Check.True(report.Settings is null, "no server settings when anything is wrong");
            Check.DoesNotContain("maybe", report.ToString());

            SettingsKit.Put(SettingsKit.Good);
            web["WEB_SITE_NAMES"] = "shop.example.com";
            web.Remove("WEB_FILES");
            WebSettingsReport good = WebSettings.Read(log, Lines(code.Call("shop_lines")), name => web.GetValueOrDefault(name));
            Check.Equal("shop.example.com | http 0.0.0.0:80 | 10.0.0.5 | temp", good.IsGood ? Shown(good.Settings!) : good.ToString());

            Environment.SetEnvironmentVariable("WEB_SITE_NAMES", "*.example.com");
            WebSettingsReport fromMachine = WebSettings.Read(log, ["OWN: wanted a text; it is missing"]);
            Check.Equal("OWN: wanted a text; it is missing\n" + Sites + "an item does not fit: a site name is one exact host name, without a wildcard", fromMachine.ToString());
        }
        finally
        {
            SettingsKit.Clear();
            Environment.SetEnvironmentVariable("WEB_SITE_NAMES", null);
        }
    }

    private static IEnumerable<string> Lines(object? list) =>
        list is Agni.Runtime.AgniList<string> lines ? [.. Enumerable.Range(0, (int)lines.Length).Select(lines.ItemAt)] : [];

    private static string Shown(WebServerSettings settings) =>
        string.Join(" ", settings.SiteNames) + " | "
        + string.Join(" ", settings.Endpoints.Select(static e => (e.Certificate is null ? "http " : e.Chain.Count == 0 ? "https " : "https+" + e.Chain.Count + " ") + e.At)) + " | "
        + (settings.Proxies.Count == 0 ? "-" : string.Join(" ", settings.Proxies)) + " | "
        + (string.Equals(settings.UploadFolder, Path.GetTempPath(), StringComparison.Ordinal) ? "temp" : settings.UploadFolder);

    private static (string Certificate, string Key) WritePair(string folder, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        string certificatePath = Path.Combine(folder, name + ".pem");
        string keyPath = Path.Combine(folder, name + ".key");
        File.WriteAllText(certificatePath, made.ExportCertificatePem());
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        return (certificatePath, keyPath);
    }
}
