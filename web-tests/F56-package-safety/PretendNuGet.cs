using System.IO.Compression;
using System.Net;
using System.Text;

namespace Agni.Web.Tests.PackageTrust;

internal sealed class PretendNuGet : HttpMessageHandler
{
    public bool Offline { get; set; }

    public string Advisories { get; set; } =
        """{"unrelated":[{"url":"https://example.invalid/other","severity":3,"versions":"[1.0.0]"}]}""";

    public Func<string, HttpResponseMessage?>? Override { get; set; }

    public bool Silent { get; set; }

    public int Requests { get; private set; }

    public string Published { get; set; } = "2026-06-24T12:00:00Z";

    public string Versions { get; set; } = """{"versions":["1.0.0","1.0.1","1.0.2","2.0.0"]}""";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = request.RequestUri!.AbsolutePath;
        Requests++;
        if (Silent)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        if (Override?.Invoke(path) is { } replaced)
        {
            return replaced;
        }

        if (Offline)
        {
            throw new HttpRequestException("Pretend offline");
        }

        string body = path switch
        {
            "/v3/index.json" => """
                {"resources":[
                  {"@type":"VulnerabilityInfo/6.7.0","@id":"https://api.nuget.org/vulnerabilities"},
                  {"@type":"PackageBaseAddress/3.0.0","@id":"https://api.nuget.org/packages/"},
                  {"@type":"RegistrationsBaseUrl/3.6.0","@id":"https://api.nuget.org/registration/"},
                  {"@type":"SearchQueryService/3.5.0","@id":"https://api.nuget.org/search"}
                ]}
                """,
            "/vulnerabilities" => """[{"@id":"https://api.nuget.org/base"},{"@id":"https://api.nuget.org/update"}]""",
            "/base" => Advisories,
            "/update" => "[]",
            "/packages/child/index.json" or "/packages/parent/index.json" => Versions,
            "/registration/child/index.json" or "/registration/parent/index.json" =>
                $$$"""{"items":[{"lower":"1.0.0","upper":"1.0.0","items":[{"catalogEntry":{"version":"1.0.0","published":"{{{Published}}}"}}]}]}""",
            "/search" => """{"data":[{"id":"Parent","owners":["Parent owner"]},{"id":"Child","owners":["Child owner"]}]}""",
            _ => throw new InvalidOperationException("Unexpected pretend request " + request.RequestUri),
        };

        return Json(body);
    }

    public static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    public static HttpResponseMessage Zipped(string body)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(body));
        }

        var content = new ByteArrayContent(packed.ToArray());
        content.Headers.ContentEncoding.Add("gzip");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
