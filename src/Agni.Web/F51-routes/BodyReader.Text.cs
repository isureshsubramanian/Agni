using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Agni.Web;

internal static partial class BodyReader
{
    public static async Task<string?> ReadTextAsync(WebRoute route, HttpContext context, RouteLimits limits, CancellationToken cancellationToken)
    {
        HttpRequest request = context.Request;
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = limits.Body + (limits.Body / 8) + 65536;
        }

        if (route.Body is not (BodyKind.Json or BodyKind.Form))
        {
            RefuseBody(request);
            return null;
        }

        if (request.Headers.ContentEncoding.Count > 0)
        {
            throw new WebFailureException(415, "packed", "Packed bodies are not accepted");
        }

        CheckType(route.Body, request.ContentType ?? string.Empty);
        if (request.ContentLength > limits.Body)
        {
            throw TooLarge();
        }

        byte[] data = await ReadAllAsync(request.Body, context, limits, cancellationToken).ConfigureAwait(false);
        try
        {
            return s_strictText.GetString(data);
        }
        catch (ArgumentException)
        {
            throw new WebFailureException(400, "bad-text", "The body is not UTF-8");
        }
    }
}
