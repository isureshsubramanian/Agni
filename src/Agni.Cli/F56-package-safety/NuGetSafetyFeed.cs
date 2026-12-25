using System.IO.Compression;
using System.Text.Json;

namespace Agni.Cli;

internal sealed class NuGetSafetyFeed(HttpClient client)
{
    private const string OfficialIndex = "https://api.nuget.org/v3/index.json";

    private const string OfficialHost = "api.nuget.org";

    private const int LargestAnswer = 32 * 1024 * 1024;

    private const int MostVulnerabilityPages = 16;

    private static readonly TimeSpan LongestRequest = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, PackagePublication> _publications = new(StringComparer.Ordinal);

    public static NuGetSafetyFeed Official { get; } = new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(6),
    }));

    public async Task<AdvisorySnapshot> AdvisoriesAsync(IReadOnlyList<RestoredPackage> packages, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        JsonElement index = await ReadAsync(OfficialIndex, cancellationToken).ConfigureAwait(false);
        JsonElement pages = await ReadOfficialAsync(Resource(index, "VulnerabilityInfo/"), cancellationToken).ConfigureAwait(false);
        if (pages.GetArrayLength() is 0 or > MostVulnerabilityPages)
        {
            throw new InvalidDataException("NuGet did not list a usable number of vulnerability pages.");
        }

        var advisories = new List<PackageAdvisory>();
        foreach (JsonElement page in pages.EnumerateArray())
        {
            JsonElement contents = await ReadOfficialAsync(Required(page, "@id"), cancellationToken).ConfigureAwait(false);
            if (contents.ValueKind == JsonValueKind.Array && contents.GetArrayLength() == 0)
            {
                continue;
            }

            foreach (JsonProperty package in contents.EnumerateObject())
            {
                foreach (JsonElement item in package.Value.EnumerateArray())
                {
                    advisories.Add(new PackageAdvisory(package.Name, Required(item, "url"),
                        item.GetProperty("severity").GetInt32(), Required(item, "versions")));
                }
            }
        }

        if (advisories.Count == 0)
        {
            throw new InvalidDataException("NuGet returned no vulnerability data.");
        }

        var versions = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (RestoredPackage package in packages)
        {
            if (!advisories.Any(item => item.Severity >= 2 && string.Equals(item.Name, package.Name, StringComparison.OrdinalIgnoreCase)
                && PackageVersionRange.Read(item.Versions).Contains(package.Version)))
            {
                continue;
            }

            try
            {
                string address = Resource(index, "PackageBaseAddress/") + package.Name.ToLowerInvariant() + "/index.json";
                JsonElement listed = await ReadOfficialAsync(address, cancellationToken).ConfigureAwait(false);
                versions[package.Name.ToLowerInvariant()] = [.. listed.GetProperty("versions").EnumerateArray().Select(static version =>
                    version.GetString() ?? throw new InvalidDataException("An available version was empty."))];
            }
            catch (Exception exception) when (Unavailable(exception, cancellationToken))
            {
                versions[package.Name.ToLowerInvariant()] = [];
            }
        }

        return new AdvisorySnapshot(now, [.. advisories.Distinct()], versions);
    }

    public static async Task<string?> SourceAsync(RestoredPackage package, CancellationToken cancellationToken)
    {
        string path = Path.Combine(Path.GetDirectoryName(package.Archive)!, ".nupkg.metadata");
        JsonElement metadata = await PackageJson.ReadAsync<JsonElement>(path, cancellationToken).ConfigureAwait(false);
        return metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty("source", out JsonElement source) ? source.GetString() : null;
    }

    public async Task<PackagePublication> PublicationAsync(RestoredPackage package, CancellationToken cancellationToken)
    {
        string key = PackageLock.Key(package.Name, package.Version) + " " + package.Archive;
        if (_publications.TryGetValue(key, out PackagePublication? known))
        {
            return known;
        }

        if (!Uri.TryCreate(await SourceAsync(package, cancellationToken).ConfigureAwait(false), UriKind.Absolute, out Uri? source) || source.Scheme != Uri.UriSchemeHttps)
        {
            return new(null, "unavailable from this source");
        }

        JsonElement index = await ReadAsync(source.AbsoluteUri, cancellationToken).ConfigureAwait(false);
        string name = package.Name.ToLowerInvariant();
        string registration = Resource(index, "RegistrationsBaseUrl/3.6.0", "RegistrationsBaseUrl/");
        JsonElement registrations = await ReadAsync(registration + name + "/index.json", cancellationToken).ConfigureAwait(false);
        DateTimeOffset? published = await PublishedAsync(registrations, package.Version, cancellationToken).ConfigureAwait(false);
        string owner = await OwnerAsync(index, package.Name, cancellationToken).ConfigureAwait(false);
        return _publications[key] = new(published, owner);
    }

    private async Task<DateTimeOffset?> PublishedAsync(JsonElement index, string version, CancellationToken cancellationToken)
    {
        foreach (JsonElement page in index.GetProperty("items").EnumerateArray())
        {
            if (PackageVersionRange.Compare(version, Required(page, "lower")) < 0
                || PackageVersionRange.Compare(version, Required(page, "upper")) > 0)
            {
                continue;
            }

            JsonElement items = page.TryGetProperty("items", out JsonElement inline) ? inline
                : (await ReadAsync(Required(page, "@id"), cancellationToken).ConfigureAwait(false)).GetProperty("items");
            foreach (JsonElement leaf in items.EnumerateArray())
            {
                JsonElement entry = leaf.GetProperty("catalogEntry");
                if (PackageVersionRange.Compare(version, Required(entry, "version")) != 0)
                {
                    continue;
                }

                if (entry.TryGetProperty("published", out JsonElement date) && date.TryGetDateTimeOffset(out DateTimeOffset published)
                    && published.Year > 1900)
                {
                    return published;
                }

                JsonElement catalog = await ReadAsync(Required(entry, "@id"), cancellationToken).ConfigureAwait(false);
                return catalog.TryGetProperty("created", out JsonElement created) && created.TryGetDateTimeOffset(out DateTimeOffset original)
                    && original.Year > 1900 ? original : null;
            }
        }

        return null;
    }

    private async Task<string> OwnerAsync(JsonElement index, string name, CancellationToken cancellationToken)
    {
        try
        {
            string address = Resource(index, "SearchQueryService/") + "?q=" + Uri.EscapeDataString("packageid:" + name)
                + "&prerelease=true&semVerLevel=2.0.0";
            JsonElement search = await ReadAsync(address, cancellationToken).ConfigureAwait(false);
            foreach (JsonElement package in search.GetProperty("data").EnumerateArray())
            {
                if (string.Equals(Required(package, "id"), name, StringComparison.OrdinalIgnoreCase)
                    && package.TryGetProperty("owners", out JsonElement owners) && owners.ValueKind == JsonValueKind.Array)
                {
                    string names = string.Join(", ", owners.EnumerateArray().Select(static owner => owner.GetString()));
                    if (!string.IsNullOrWhiteSpace(names))
                    {
                        return names;
                    }
                }
            }
        }
        catch (Exception exception) when (Unavailable(exception, cancellationToken))
        {
            return "unavailable from this source";
        }

        return "unavailable from this source";
    }

    private Task<JsonElement> ReadOfficialAsync(string address, CancellationToken cancellationToken) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && uri.IsDefaultPort
            && string.Equals(uri.IdnHost, OfficialHost, StringComparison.OrdinalIgnoreCase)
            ? ReadAsync(address, cancellationToken)
            : throw new InvalidDataException($"Official NuGet data must come from {OfficialHost}.");

    private async Task<JsonElement> ReadAsync(string address, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("A NuGet resource must use HTTPS.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(LongestRequest);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        using HttpResponseMessage response = await SendAsync(request, uri, limit.Token, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string encoding = string.Join(',', response.Content.Headers.ContentEncoding);
        await using Stream sent = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
        await using Stream stream = encoding.ToLowerInvariant() switch
        {
            "" or "identity" => sent,
            "gzip" => new GZipStream(sent, CompressionMode.Decompress),
            _ => throw new InvalidDataException("NuGet answered with an unknown content encoding."),
        };
        using MemoryStream body = await ReadLimitedAsync(stream, limit.Token).ConfigureAwait(false);
        using JsonDocument document = await JsonDocument.ParseAsync(body, cancellationToken: limit.Token).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, Uri uri, CancellationToken limit, CancellationToken cancellationToken)
    {
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit).ConfigureAwait(false);
        }
        catch (OperationCanceledException canceled) when (!cancellationToken.IsCancellationRequested)
        {
            throw new HttpRequestException(NoConnection(uri.IdnHost), canceled);
        }
    }

    internal static string NoConnection(string site) =>
        $"No connection to {site} was possible within the time limit. A firewall on this computer that asks about new programs may be "
        + "holding the connection back: allow dotnet to connect, or check the internet connection.";

    private static async Task<MemoryStream> ReadLimitedAsync(Stream stream, CancellationToken cancellationToken)
    {
        var body = new MemoryStream();
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (body.Length + count > LargestAnswer)
            {
                await body.DisposeAsync().ConfigureAwait(false);
                throw new InvalidDataException("A NuGet answer was too large.");
            }

            body.Write(buffer, 0, count);
        }

        body.Position = 0;
        return body;
    }

    internal static bool Unavailable(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException or JsonException or InvalidDataException or InvalidOperationException
            or KeyNotFoundException or FormatException or OverflowException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    private static string Resource(JsonElement index, params string[] types)
    {
        foreach (string type in types)
        {
            foreach (JsonElement resource in index.GetProperty("resources").EnumerateArray())
            {
                if (Required(resource, "@type").StartsWith(type, StringComparison.Ordinal))
                {
                    return Required(resource, "@id");
                }
            }
        }

        throw new InvalidDataException($"NuGet did not advertise {types[0]}.");
    }

    private static string Required(JsonElement element, string name) =>
        element.GetProperty(name).GetString() ?? throw new InvalidDataException($"NuGet did not provide '{name}'.");
}
