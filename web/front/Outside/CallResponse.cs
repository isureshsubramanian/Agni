using System.Globalization;
using System.Net.Http.Headers;

namespace AgniWeb.Front;

internal static class CallResponse
{
    internal static async Task<string?> CheckAsync(HttpContent content, CallPolicy policy, CancellationToken cancellationToken)
    {
        var headers = content.Headers.NonValidated;
        int limit = policy.MaximumOutputBytes;
        if (!headers.TryGetValues("Content-Type", out var media) || media.Count != 1 || !CheckedReply.IsJson(media.ToString())
            || headers.TryGetValues("Content-Encoding", out var encodings)
                && (encodings.Count != 1 || !encodings.ToString().Equals("identity", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        long? declared = null;
        if (headers.TryGetValues("Content-Length", out var sizes))
        {
            if (sizes.Count != 1 || !long.TryParse(sizes.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long size)
                || size <= 0 || size > limit)
            {
                return null;
            }

            declared = size;
        }

        await using Stream source = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        byte[]? data = await CompleteBody.ReadAsync(source, declared, limit, cancellationToken).ConfigureAwait(false);
        return data is not null && DataCheck.CheckTaken(data, policy.Gives) is { Refusal: null } checkedBody
            ? checkedBody.Clean : null;
    }

    internal static bool RetryAfter(HttpResponseHeaders headers, DateTimeOffset now, out TimeSpan? requested)
    {
        requested = null;
        if (!headers.NonValidated.TryGetValues("Retry-After", out var values))
        {
            return true;
        }

        if (values.Count != 1 || !RetryConditionHeaderValue.TryParse(values.ToString(), out var hint))
        {
            return false;
        }

        requested = hint.Delta ?? (hint.Date > now ? hint.Date - now : TimeSpan.Zero);
        return requested >= TimeSpan.Zero;
    }
}
