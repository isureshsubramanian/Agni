using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;

namespace Agni.Web;

internal sealed class WebTestSites : IDisposable
{
    private const int MostAnswerBytes = 1_000_000;

    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, Outgoing> _sites = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _answers = new(StringComparer.Ordinal);
    private string? _missing;

    public string? Missing => Volatile.Read(ref _missing);

    public void Use() => PretendedSites.Now = For;

    public void Pretend(string site, string text) => _answers[site] = text;

    private Outgoing For(string site) => _sites.GetOrAdd(site, name => new Outgoing([name], TimeProvider.System, s_limit, MostAnswerBytes, new Handler(this)));

    public void Dispose()
    {
        foreach (Outgoing site in _sites.Values)
        {
            site.Dispose();
        }
    }

    private static string Named(Uri address) =>
        "https://" + address.IdnHost.ToLowerInvariant() + (address.IsDefaultPort ? string.Empty : ":" + address.Port.ToString(CultureInfo.InvariantCulture));

    private HttpResponseMessage Answer(HttpRequestMessage request)
    {
        string site = Named(request.RequestUri ?? throw new HttpRequestException("The call has no address."));
        if (!_answers.TryGetValue(site, out string? text))
        {
            Interlocked.CompareExchange(ref _missing, site, null);
            throw new HttpRequestException("A test calls no other site.");
        }

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = request,
            Content = new StringContent(text, Encoding.UTF8, "application/json"),
        };
    }

    private sealed class Handler(WebTestSites sites) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(sites.Answer(request));
        }
    }
}
