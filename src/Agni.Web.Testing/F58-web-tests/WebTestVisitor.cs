using System.Collections.Concurrent;
using System.Net;
using Agni.Runtime;
using Microsoft.Net.Http.Headers;

namespace Agni.Web;

internal sealed class WebTestVisitor(WebTestServer server, IPAddress address)
{
    private readonly ConcurrentDictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public WebTestServer Server { get; } = server;

    public IPAddress Address { get; } = address;

    public string? Key { get; set; }

    public string? Cookies => _cookies.IsEmpty ? null : string.Join("; ", _cookies.OrderBy(static pair => pair.Key, StringComparer.Ordinal).Select(static pair => pair.Key + "=" + pair.Value));

    public void Keep(string name, string value) => _cookies[name] = value;

    public void Keep(IEnumerable<string> written, DateTimeOffset now)
    {
        foreach (string line in written)
        {
            if (!SetCookieHeaderValue.TryParse(line, out SetCookieHeaderValue? cookie) || cookie.Name.Value is not { } name)
            {
                continue;
            }

            if (cookie.MaxAge is { } age ? age <= TimeSpan.Zero : cookie.Expires is { } expires && expires <= now)
            {
                _cookies.TryRemove(name, out _);
                continue;
            }

            _cookies[name] = cookie.Value.Value ?? string.Empty;
        }
    }
}

internal sealed record WebTestPerson(WebTestVisitor Visitor, string Name, IReadOnlyList<string> Roles, bool Fresh, SourceLocation Location)
{
    public bool IsProgram { get; init; }
}
