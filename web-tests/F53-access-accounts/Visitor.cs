using System.Text;
using System.Text.Json;

namespace Agni.Web.Tests.Accounts;

internal sealed class Visitor : IDisposable
{
    private readonly HttpClient _client;
    private readonly string? _from;
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public Visitor(Uri address, string? from = null)
    {
        _from = from;
        _client = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(60) };
    }

    public string? Session
    {
        get => _cookies.GetValueOrDefault("__Host-session");
        set => Set("__Host-session", value);
    }

    public string? Authorization { get; set; }

    public string? Step
    {
        get => _cookies.GetValueOrDefault("__Host-step");
        set => Set("__Host-step", value);
    }

    public string? Known => _cookies.GetValueOrDefault("__Host-known");

    public static string Json(params (string Name, object Value)[] fields) =>
        JsonSerializer.Serialize(fields.ToDictionary(static field => field.Name, static field => field.Value));

    public Task<Reply> PostAsync(string path, string body, CancellationToken cancellationToken, string type = "application/json", string? site = "same-origin") =>
        SendAsync(HttpMethod.Post, path, new StringContent(body, Encoding.UTF8, type), site, cancellationToken);

    public Task<Reply> PostAsync(string path, HttpContent body, CancellationToken cancellationToken) => SendAsync(HttpMethod.Post, path, body, "same-origin", cancellationToken);

    public Task<Reply> GetAsync(string path, CancellationToken cancellationToken, string? site = "same-origin") =>
        SendAsync(HttpMethod.Get, path, null, site, cancellationToken);

    public void Dispose() => _client.Dispose();

    private void Set(string name, string? value)
    {
        if (value is null)
        {
            _cookies.Remove(name);
        }
        else
        {
            _cookies[name] = value;
        }
    }

    private async Task<Reply> SendAsync(HttpMethod method, string path, HttpContent? content, string? site, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        if (Authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", Authorization);
        }

        if (_from is not null)
        {
            request.Headers.Add("X-Forwarded-For", _from);
        }

        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(static pair => pair.Key + "=" + pair.Value)));
        }

        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var set = new List<string>();
        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? lines))
        {
            foreach (string line in lines)
            {
                set.Add(line);
                string pair = line.Split(';')[0];
                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                string name = pair[..equals];
                string value = pair[(equals + 1)..];
                bool gone = value.Length == 0 || line.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase);
                Set(name, gone ? null : value);
            }
        }

        string? location = response.Headers.Location?.ToString();
        return new Reply((int)response.StatusCode, text, set, location) { Cache = response.Headers.CacheControl?.ToString() ?? string.Empty, Type = response.Content.Headers.ContentType?.ToString() ?? string.Empty };
    }
}

internal sealed record Reply(int Status, string Body, IReadOnlyList<string> Cookies, string? Location)
{
    public string Cache { get; init; } = string.Empty;

    public string Type { get; init; } = string.Empty;

    public string Field(string name)
    {
        using JsonDocument json = JsonDocument.Parse(Body);
        return json.RootElement.GetProperty(name).ValueKind == JsonValueKind.String ? json.RootElement.GetProperty(name).GetString()! : json.RootElement.GetProperty(name).GetRawText();
    }

    public string[] Texts(string name)
    {
        using JsonDocument json = JsonDocument.Parse(Body);
        return [.. json.RootElement.GetProperty(name).EnumerateArray().Select(static item => item.GetString()!)];
    }

    public string Kind => Body.Contains("\"type\"", StringComparison.Ordinal) ? Field("type").Split('#')[^1] : string.Empty;

    public override string ToString() => Status + " " + Body;
}
