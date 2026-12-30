using System.Net;

namespace AgniWeb.Tests.Data;

internal sealed class CallFixture(int first, string answer, string? retry = null, string? encoding = null) : HttpMessageHandler
{
    internal List<(string? Key, string Text)> Sent { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : null;
        string input = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Add((key, input));
        var response = new HttpResponseMessage(Sent.Count == 1 ? (HttpStatusCode)first : HttpStatusCode.OK)
        {
            Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json")
        };
        if (retry is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", retry);
        }

        if (encoding is not null)
        {
            response.Content.Headers.ContentEncoding.Add(encoding);
        }

        return response;
    }
}
