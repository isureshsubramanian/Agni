using System.Net;

namespace Agni.Web;

public sealed partial class WebServerSettings
{
    public required IReadOnlyList<string> SiteNames { get; init; }

    public bool ListenedAddressIsName { get; init; }

    public required IRequestLog Log { get; init; }

    public IReadOnlyList<string> OtherSites { get; init; } = [];

    public IReadOnlyList<IPAddress> Proxies { get; init; } = [];

    public IReadOnlyList<WebEndpoint> Endpoints { get; init; } = [];

    public IReadOnlyList<StaticFile> Files { get; init; } = [];

    public int AtOnce { get; init; } = 1000;

    public int PerVisitor { get; init; } = 50;

    public RouteLimits Limits { get; init; } = new();

    public TimeSpan HeadersTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan SlowDataGrace { get; init; } = TimeSpan.FromSeconds(5);

    public double SlowestBytesPerSecond { get; init; } = 240;

    public double SlowestAnswerBytesPerSecond { get; init; } = 240;

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    public IWhoIsAsking WhoIsAsking { get; init; } = NobodyIsAsking.Instance;

    public string UploadFolder { get; init; } = Path.GetTempPath();

    public string? FilesFolder { get; init; }

    internal Access.PuzzleLevels Puzzles { get; set; } = Access.PuzzleLevels.Product;

    internal List<string> Problems()
    {
        var problems = new List<string>();
        if (SiteNames is null || SiteNames.Count == 0)
        {
            problems.Add("name at least one site name");
        }
        else
        {
            problems.AddRange(SiteNames.Where(static name => !IsHostName(name)).Select(static name => "the site name '" + name + "' is not a plain host name"));
        }

        problems.AddRange(OtherSites.Where(static site => !site.StartsWith("https://", StringComparison.Ordinal) || !IsHostName(site["https://".Length..]))
            .Select(static site => "the other site '" + site + "' must be https:// and a host name"));
        if (AtOnce is < 1 or > 100_000)
        {
            problems.Add("AtOnce must be from 1 to 100000");
        }

        if (PerVisitor < 1 || PerVisitor > AtOnce)
        {
            problems.Add("PerVisitor must be from 1 to AtOnce");
        }

        if (Limits.IsBelowOne() || Limits.IsAbove(RouteLimits.Highest))
        {
            problems.Add("the limits must be from 1 to the fixed maximum");
        }

        if (HeadersTimeout <= TimeSpan.Zero || SlowDataGrace < TimeSpan.FromSeconds(1) || SlowestBytesPerSecond <= 0 || SlowestAnswerBytesPerSecond <= 0)
        {
            problems.Add("the time limits and data rates must be above zero, with at least one second of grace");
        }

        foreach (WebEndpoint endpoint in Endpoints)
        {
            if (endpoint.UsedProtocols.HasFlag(Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http3))
            {
                problems.Add("HTTP/3 is off: " + endpoint.At);
            }

            if (endpoint.Certificate is null && !IPAddress.IsLoopback(endpoint.At.Address) && Proxies.Count == 0)
            {
                problems.Add("plain HTTP on " + endpoint.At + " needs https, this computer only, or a listed proxy");
            }
        }

        problems.AddRange(Files.Where(static file => !file.Address.StartsWith('/') || file.Address.EndsWith('/'))
            .Select(static file => "the file address '" + file.Address + "' must start with / and not end with /"));
        return problems;
    }

    private static bool IsHostName(string name) =>
        name.Length is > 0 and <= 253 && name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '-') && !name.StartsWith('.') && !name.EndsWith('.');
}
