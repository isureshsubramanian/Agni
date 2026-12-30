using System.Data.Common;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal static class NoticeChannel
{
    internal static SslClientAuthenticationOptions OperatorOptions(Uri endpoint, X509Certificate2 clientCertificate,
        X509Certificate2 serviceCertificate, bool localhostTest)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(clientCertificate);
        ArgumentNullException.ThrowIfNull(serviceCertificate);
        if (!endpoint.IsAbsoluteUri || (localhostTest && endpoint.Host != "localhost"))
        {
            throw new ArgumentException("Use an absolute delivery address. Test certificates are only for localhost.", nameof(endpoint));
        }

        using AsymmetricAlgorithm? key = (AsymmetricAlgorithm?)clientCertificate.GetRSAPrivateKey() ?? clientCertificate.GetECDsaPrivateKey();
        if (key is null || !Permits(clientCertificate, "1.3.6.1.5.5.7.3.2"))
        {
            throw new ArgumentException("Use a current TLS client certificate with its private signing key.", nameof(clientCertificate));
        }

        if (!Permits(serviceCertificate, "1.3.6.1.5.5.7.3.1")
            || !serviceCertificate.MatchesHostname(endpoint.IdnHost, allowWildcards: true, allowCommonName: false))
        {
            throw new ArgumentException("Use a current TLS server certificate for the delivery address.", nameof(serviceCertificate));
        }

        byte[] expected = serviceCertificate.RawData;
        return new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            AllowTlsResume = false,
            AllowRenegotiation = false,
            ClientCertificates = [clientCertificate],
            CertificateChainPolicy = localhostTest ? new X509ChainPolicy { DisableCertificateDownloads = true } : null,
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                (errors == SslPolicyErrors.None || localhostTest && errors == SslPolicyErrors.RemoteCertificateChainErrors)
                && certificate is X509Certificate2 peer && peer.RawDataMemory.Span.SequenceEqual(expected)
                && Current(peer) && Current(clientCertificate),
        };
    }

    private static bool Current(X509Certificate2 certificate)
    {
        DateTime now = DateTime.UtcNow;
        return certificate.NotBefore.ToUniversalTime() <= now && now < certificate.NotAfter.ToUniversalTime();
    }

    private static bool Permits(X509Certificate2 certificate, string purpose) =>
        Current(certificate)
        && !certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(static value => value.CertificateAuthority)
        && !certificate.Extensions.OfType<X509KeyUsageExtension>().Any(static value => !value.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
        && certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(value => value.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == purpose));

    internal static HttpClient CreateClient(Uri endpoint, byte[]? localhostCertificate, SslClientAuthenticationOptions? mutual)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttps || endpoint.Host.Length == 0
            || endpoint.UserInfo.Length != 0 || endpoint.Fragment.Length != 0 || endpoint.Port <= 0 || !endpoint.IsWellFormedOriginalString())
        {
            throw new ArgumentException("Use an HTTPS delivery address without a user name, password or fragment.", nameof(endpoint));
        }

        if (localhostCertificate is not null && (endpoint.Host != "localhost" || localhostCertificate.Length == 0))
        {
            throw new ArgumentException("A test certificate is only for localhost.", nameof(localhostCertificate));
        }

        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            ActivityHeadersPropagator = null,
            MaxResponseHeadersLength = 16,
            MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.Zero,
        };
        if (mutual is not null)
        {
            handler.SslOptions = mutual;
            handler.PlaintextStreamFilter = static (context, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return context.PlaintextStream is SslStream { IsMutuallyAuthenticated: true }
                    ? ValueTask.FromResult(context.PlaintextStream)
                    : ValueTask.FromException<Stream>(new HttpRequestException("The delivery service must authenticate the client certificate."));
            };
        }
        else if (localhostCertificate is not null)
        {
            byte[] expected = [.. localhostCertificate];
            handler.SslOptions.AllowTlsResume = false;
            handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                && certificate is X509Certificate2 peer && peer.RawDataMemory.Span.SequenceEqual(expected)
                && peer.NotBefore.ToUniversalTime() <= DateTime.UtcNow && DateTime.UtcNow < peer.NotAfter.ToUniversalTime();
        }

        return new HttpClient(handler) { BaseAddress = endpoint, Timeout = TimeSpan.FromSeconds(30) };
    }

    internal static async Task<MailClaim> ClaimAsync(RowProvider provider, OpenDataConnectionAsync open,
        IReadOnlyDictionary<string, string> commands, IReadOnlyList<object> claimValues, int perMinute, CancellationToken cancellationToken)
    {
        await using DbConnection db = await open(null, cancellationToken).ConfigureAwait(false);
        await using DbTransaction tx = await db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using DbCommand claim = DatabaseCommands.Prepare(db, tx, provider, commands["claim"], claimValues);
        if (await claim.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            return MailClaim.Unavailable;
        }

        await using DbCommand slot = DatabaseCommands.Prepare(db, tx, provider, commands["notice-slot"], [(long)perMinute]);
        if (await slot.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            return MailClaim.Limited;
        }

        cancellationToken.ThrowIfCancellationRequested();
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return MailClaim.Claimed;
    }

    internal static async Task<MailState> PostAsync(HttpClient client, string reference,
        ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, client.BaseAddress)
        {
            Content = new ReadOnlyMemoryContent(body),
        };
        request.Content.Headers.ContentType = new("application/json");
        request.Headers.Add("Idempotency-Key", reference);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? MailState.Sent : MailState.Uncertain;
    }
}
