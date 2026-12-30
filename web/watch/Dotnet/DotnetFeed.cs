using System.Net.Security;

namespace AgniWatch.Dotnet;

internal static class DotnetFeed
{
    public const int MaxBytes = 20 * 1024 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const int MaxRedirects = 5;
    private const int ChunkSize = 16 * 1024;

    public static async Task<string> DownloadAsync(Uri uri, CancellationToken cancellationToken)
    {
        using SocketsHttpHandler handler = CreateHandler();
        return await DownloadAsync(uri, handler, TimeProvider.System, cancellationToken).ConfigureAwait(false);
    }

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = Timeout,
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = static (_, _, _, errors) => IsTrustedCertificate(errors),
        },
    };

    internal static bool IsTrustedCertificate(SslPolicyErrors errors) => errors == SslPolicyErrors.None;

    internal static bool IsAllowedUri(Uri uri) =>
        uri.IsAbsoluteUri
        && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        && uri.UserInfo.Length == 0
        && uri.Host.Length > 0;

    internal static bool IsAllowedRedirect(Uri current, Uri next) =>
        IsAllowedUri(next)
        && string.Equals(next.Host, current.Host, StringComparison.OrdinalIgnoreCase)
        && next.Port == current.Port;

    internal static async Task<string> DownloadAsync(Uri uri, HttpMessageHandler handler, TimeProvider time, CancellationToken cancellationToken)
    {
        if (!IsAllowedUri(uri))
        {
            throw new IOException("Only HTTPS addresses without user names are allowed.");
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using ITimer timer = time.CreateTimer(static state => ((CancellationTokenSource)state!).Cancel(), limit, Timeout, System.Threading.Timeout.InfiniteTimeSpan);
        using HttpClient client = new(handler, disposeHandler: false);
        try
        {
            Uri current = uri;
            for (int hop = 0; hop <= MaxRedirects; hop++)
            {
                using HttpRequestMessage request = new(HttpMethod.Get, current);
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop == MaxRedirects)
                    {
                        throw new IOException("Microsoft's server redirected too many times.");
                    }

                    Uri? location = response.Headers.Location;
                    if (location is null)
                    {
                        throw new IOException("Microsoft's server sent a redirect without an address.");
                    }

                    Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (!IsAllowedRedirect(current, next))
                    {
                        throw new IOException("Microsoft's server tried to redirect to another address or without HTTPS.");
                    }

                    current = next;
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new IOException($"Microsoft's server answered with status {status}.");
                }

                if (response.Content.Headers.ContentLength > MaxBytes)
                {
                    throw new IOException("The downloaded list is larger than 20 MB.");
                }

                return await ReadTextAsync(response.Content, limit.Token).ConfigureAwait(false);
            }

            throw new IOException("Microsoft's server redirected too many times.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("Downloading Microsoft's list took longer than 30 seconds.");
        }
    }

    private static async Task<string> ReadTextAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream memory = new();
        byte[] buffer = new byte[ChunkSize];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxBytes)
            {
                throw new IOException("The downloaded list is larger than 20 MB.");
            }

            memory.Write(buffer, 0, read);
        }

        ReadOnlySpan<byte> bytes = memory.GetBuffer().AsSpan(0, (int)memory.Length);
        if (bytes.StartsWith(System.Text.Encoding.UTF8.Preamble))
        {
            bytes = bytes[System.Text.Encoding.UTF8.Preamble.Length..];
        }

        try
        {
            return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (ArgumentException problem)
        {
            throw new IOException("The downloaded list is not valid UTF-8 text.", problem);
        }
    }
}
