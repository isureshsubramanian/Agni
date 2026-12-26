using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace Agni.Web;

internal sealed class WebTestExchange : IDisposable
{
    private readonly DefaultHttpContext _context;
    private readonly MemoryStream _body = new();
    private readonly Life _life = new();

    public WebTestExchange(string method, string address, IPAddress from, string? cookies, string? key, string? contentType, string body)
    {
        var features = new FeatureCollection();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature { Method = method, RawTarget = address, Scheme = "http", Protocol = "HTTP/1.1" });
        features.Set<IHttpResponseFeature>(new Response(_body));
        features.Set<IHttpResponseBodyFeature>(new StreamResponseBodyFeature(_body));
        features.Set<IHttpRequestLifetimeFeature>(_life);
        _context = new DefaultHttpContext(features);
        _context.Request.Host = new HostString(WebTestServer.SiteName);
        _context.Connection.RemoteIpAddress = from;
        _context.Connection.LocalIpAddress = IPAddress.Loopback;
        if (key is null)
        {
            _context.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        }
        else
        {
            _context.Request.Headers.Authorization = "Bearer " + key;
        }

        if (cookies is not null)
        {
            _context.Request.Headers.Cookie = cookies;
        }

        if (contentType is not null)
        {
            byte[] data = Encoding.UTF8.GetBytes(body);
            _context.Request.ContentType = contentType;
            _context.Request.ContentLength = data.Length;
            _context.Request.Body = new MemoryStream(data, writable: false);
        }
    }

    public HttpContext Context => _context;

    public bool WasCut => _life.WasCut;

    public int Status => _context.Response.StatusCode;

    public string Text => Encoding.UTF8.GetString(_body.GetBuffer(), 0, (int)_body.Length);

    public IEnumerable<string> SetCookies => _context.Response.Headers.SetCookie.OfType<string>();

    public IEnumerable<KeyValuePair<string, string>> Headers =>
        _context.Response.Headers.SelectMany(static header => Values(header.Value).Select(value => KeyValuePair.Create(header.Key, value)));

    public void Add(IReadOnlyDictionary<string, string> headers, long? declaredLength)
    {
        foreach ((string name, string value) in headers)
        {
            _context.Request.Headers[name] = value;
        }

        if (declaredLength is { } length)
        {
            _context.Request.ContentLength = length;
        }
    }

    public void Dispose()
    {
        _body.Dispose();
        _life.Dispose();
    }

    private static IEnumerable<string> Values(StringValues values) =>
        values.OfType<string>().Select(static value => value.Replace('\n', ' ').Replace('\r', ' '));

    private sealed class Response(MemoryStream body) : HttpResponseFeature
    {
        public override bool HasStarted => body.Length > 0;
    }

    private sealed class Life : IHttpRequestLifetimeFeature, IDisposable
    {
        private readonly CancellationTokenSource _cut = new();

        public CancellationToken RequestAborted { get; set; }

        public bool WasCut => _cut.IsCancellationRequested;

        public Life() => RequestAborted = _cut.Token;

        public void Abort() => _cut.Cancel();

        public void Dispose() => _cut.Dispose();
    }
}
