using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Agni.Runtime;

namespace Agni.Web;

public static class WebSettings
{
    private const string ListSeparator = ",";

    private static readonly string[] Order =
        [WebSettingNames.SiteNames, WebSettingNames.Listen, WebSettingNames.Certificate, WebSettingNames.CertificateKey, WebSettingNames.TrustedProxies, WebSettingNames.Files];

    public static WebSettingsReport Read(IRequestLog log, IEnumerable<string> programProblems) =>
        Read(log, programProblems, SettingsSteps.Value);

    public static WebSettingsReport Read(IRequestLog log, IEnumerable<string> programProblems, Func<string, string?> environment) =>
        Read(log, programProblems, environment, needsFiles: false);

    public static WebSettingsReport Read(IRequestLog log, IEnumerable<string> programProblems, Func<string, string?> environment, bool needsFiles)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(programProblems);
        ArgumentNullException.ThrowIfNull(environment);
        var found = new List<(string Name, string Line)>();
        void Report(string name, string wrong) => found.Add((name, SettingsKinds.Line(name, Wanted(name), wrong)));
        string Raw(string name) => environment(name) ?? string.Empty;

        List<IPEndPoint> endpoints = Endpoints(Raw(WebSettingNames.Listen), Report);
        bool outside = endpoints.Exists(static endpoint => !IPAddress.IsLoopback(endpoint.Address));
        List<string> sites = SiteNames(Raw(WebSettingNames.SiteNames), outside, Report);
        string namedProxies = Raw(WebSettingNames.TrustedProxies);
        List<IPAddress> proxies = Proxies(namedProxies, Report);
        (X509Certificate2? certificate, X509Certificate2Collection chain) =
            Certificate(Raw(WebSettingNames.Certificate), Raw(WebSettingNames.CertificateKey), outside && namedProxies.Length == 0, Report);
        string? folder = Folder(Raw(WebSettingNames.Files), Report);
        if (needsFiles && Raw(WebSettingNames.Files).Length == 0)
        {
            Report(WebSettingNames.Files, SettingsKinds.Missing + ", and it is needed because a route of this program asks for files: Files");
        }

        List<string> problems = [.. programProblems, .. found.OrderBy(static f => Array.IndexOf(Order, f.Name)).Select(static f => f.Line)];
        if (problems.Count > 0)
        {
            certificate?.Dispose();
            foreach (X509Certificate2 above in chain)
            {
                above.Dispose();
            }

            return new WebSettingsReport(null, problems);
        }

        var settings = new WebServerSettings
        {
            SiteNames = sites,
            ListenedAddressIsName = Raw(WebSettingNames.SiteNames).Length == 0 && !outside,
            Log = log,
            Proxies = proxies,
            Endpoints = [.. endpoints.Select(endpoint => new WebEndpoint(endpoint, certificate) { Chain = chain })],
            UploadFolder = folder ?? Path.GetTempPath(),
            FilesFolder = folder,
        };
        return new WebSettingsReport(settings, problems);
    }

    private static string Wanted(string name) => name switch
    {
        WebSettingNames.SiteNames => "the host names of the site, such as shop.example.com,www.shop.example.com",
        WebSettingNames.Listen => "the addresses to listen on, such as 127.0.0.1:8080 or [::1]:8443, separated by commas",
        WebSettingNames.Certificate => "the full path of the HTTPS certificate file, in PEM form",
        WebSettingNames.CertificateKey => "the full path of the key file of that certificate, in PEM form",
        WebSettingNames.TrustedProxies => "the exact addresses of the proxies in front of the server, such as 10.0.0.5, separated by commas",
        _ => "the full path of an existing folder for the files of the server",
    };

    private static List<string>? Items(string name, string value, Action<string, string> report)
    {
        string problem = SettingsSteps.Problem(value, SettingsKinds.Text);
        if (problem.Length > 0)
        {
            report(name, problem);
            return null;
        }

        if (value.Any(char.IsWhiteSpace))
        {
            report(name, "it holds a space; write the items separated by commas only");
            return null;
        }

        string[] items = value.Split(ListSeparator);
        if (items.Any(static item => item.Length == 0))
        {
            report(name, "it has an empty item between commas");
            return null;
        }

        if (items.Distinct(StringComparer.Ordinal).Count() != items.Length)
        {
            report(name, "it names one item twice");
            return null;
        }

        return [.. items];
    }

    private static List<IPEndPoint> Endpoints(string value, Action<string, string> report)
    {
        if (value.Length == 0)
        {
            return [WebAddressText.Endpoint(WebSettingNames.ThisComputer)!];
        }

        List<string>? items = Items(WebSettingNames.Listen, value, report);
        if (items is null)
        {
            return [];
        }

        List<IPEndPoint?> endpoints = [.. items.Select(WebAddressText.Endpoint)];
        if (endpoints.Contains(null))
        {
            report(WebSettingNames.Listen, "an item is not an exact address and port; a name or a range is not used, and an IPv6 address stands in [ ]");
            return [];
        }

        return [.. endpoints.OfType<IPEndPoint>()];
    }

    private static List<string> SiteNames(string value, bool outside, Action<string, string> report)
    {
        if (value.Length == 0)
        {
            if (outside)
            {
                report(WebSettingNames.SiteNames, SettingsKinds.Missing + ", and it is needed because WEB_LISTEN listens outside this computer");
            }

            return [WebSettingNames.ThisComputerName];
        }

        List<string>? items = Items(WebSettingNames.SiteNames, value, report);
        if (items is null)
        {
            return [];
        }

        if (items.Select(WebAddressText.HostNameProblem).FirstOrDefault(static p => p is not null) is { } problem)
        {
            report(WebSettingNames.SiteNames, "an item does not fit: " + problem);
            return [];
        }

        return items;
    }

    private static List<IPAddress> Proxies(string value, Action<string, string> report)
    {
        if (value.Length == 0)
        {
            return [];
        }

        List<string>? items = Items(WebSettingNames.TrustedProxies, value, report);
        if (items is null)
        {
            return [];
        }

        if (items.Exists(static item => item.Contains('/', StringComparison.Ordinal)))
        {
            report(WebSettingNames.TrustedProxies, "an item is a range; name each proxy by its one exact address");
            return [];
        }

        List<IPAddress?> addresses = [.. items.Select(WebAddressText.Address)];
        if (addresses.Contains(null))
        {
            report(WebSettingNames.TrustedProxies, "an item is not an exact address written in its usual short form");
            return [];
        }

        if (addresses.Exists(static address => address!.IsIPv4MappedToIPv6))
        {
            report(WebSettingNames.TrustedProxies, "an item is an IPv4 address written as IPv6; write it as in 10.0.0.5");
            return [];
        }

        if (addresses.Exists(static address => address!.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)))
        {
            report(WebSettingNames.TrustedProxies, "an item is not the address of one computer");
            return [];
        }

        return [.. addresses.OfType<IPAddress>()];
    }

    private static (X509Certificate2? Own, X509Certificate2Collection Chain) Certificate(string certificate, string key, bool needed, Action<string, string> report)
    {
        if (certificate.Length == 0 && key.Length == 0)
        {
            if (needed)
            {
                report(WebSettingNames.Certificate, SettingsKinds.Missing + ", and it is needed because WEB_LISTEN listens outside this computer without a proxy named in WEB_TRUSTED_PROXIES");
                report(WebSettingNames.CertificateKey, SettingsKinds.Missing + ", and it comes with WEB_CERTIFICATE");
            }

            return (null, []);
        }

        bool certificateFile = IsFile(WebSettingNames.Certificate, certificate, WebSettingNames.CertificateKey, report);
        bool keyFile = IsFile(WebSettingNames.CertificateKey, key, WebSettingNames.Certificate, report);
        if (!certificateFile || !keyFile)
        {
            return (null, []);
        }

        try
        {
            X509Certificate2 own = Usable(X509Certificate2.CreateFromPemFile(certificate, key));
            return (own, ChainOf(certificate, own));
        }
        catch (Exception problem) when (problem is CryptographicException or ArgumentException)
        {
            report(WebSettingNames.CertificateKey, "it cannot be read together with WEB_CERTIFICATE: the files are not PEM, or the key does not fit the certificate");
        }
        catch (IOException)
        {
            report(WebSettingNames.CertificateKey, "it or WEB_CERTIFICATE cannot be read");
        }
        catch (UnauthorizedAccessException)
        {
            report(WebSettingNames.CertificateKey, "it or WEB_CERTIFICATE may not be read by this program");
        }

        return (null, []);
    }

    private static X509Certificate2 Usable(X509Certificate2 written)
    {
        if (!OperatingSystem.IsWindows())
        {
            return written;
        }

        using (written)
        {
            byte[] exported = written.Export(X509ContentType.Pkcs12);
            try
            {
                return X509CertificateLoader.LoadPkcs12(exported, null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(exported);
            }
        }
    }

    private static X509Certificate2Collection ChainOf(string certificate, X509Certificate2 own)
    {
        var all = new X509Certificate2Collection();
        all.ImportFromPemFile(certificate);
        var chain = new X509Certificate2Collection();
        foreach (X509Certificate2 found in all)
        {
            if (found.RawDataMemory.Span.SequenceEqual(own.RawDataMemory.Span))
            {
                found.Dispose();
            }
            else
            {
                chain.Add(found);
            }
        }

        return chain;
    }

    private static bool IsFile(string name, string value, string partner, Action<string, string> report)
    {
        if (value.Length == 0)
        {
            report(name, SettingsKinds.Missing + ", and it comes with " + partner);
            return false;
        }

        string problem = SettingsSteps.Problem(value, SettingsKinds.Text);
        if (problem.Length == 0 && !(Path.IsPathFullyQualified(value) && File.Exists(value)))
        {
            problem = "it is not the full path of an existing file";
        }

        if (problem.Length > 0)
        {
            report(name, problem);
            return false;
        }

        return true;
    }

    private static string? Folder(string value, Action<string, string> report)
    {
        if (value.Length == 0)
        {
            return null;
        }

        string problem = SettingsSteps.Problem(value, SettingsKinds.Text);
        if (problem.Length == 0 && !(Path.IsPathFullyQualified(value) && Directory.Exists(value)))
        {
            problem = "it is not the full path of an existing folder";
        }
        else if (problem.Length == 0 && new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value))).LinkTarget is not null)
        {
            problem = "it is a link to another folder; name the real folder";
        }

        if (problem.Length > 0)
        {
            report(WebSettingNames.Files, problem);
            return null;
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }
}
