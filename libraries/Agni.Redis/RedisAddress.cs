using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Agni.Redis;

internal sealed class RedisAddress(string host, int port, IPAddress? ip, bool tls, byte[] user, byte[] password)
{
    private const int MaxAddressLength = 8192;

    internal byte[] User { get; } = user;
    internal byte[] Password { get; } = password;

    internal static RedisAddress Parse(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            throw new RedisProblem("NoAddress", "Set REDIS_URL before opening Redis.");
        }

        bool tls = address.StartsWith("rediss://", StringComparison.Ordinal);
        if (address.Length > MaxAddressLength || !tls && !address.StartsWith("redis://", StringComparison.Ordinal))
        {
            throw Invalid();
        }

        string authority = address[(tls ? 9 : 8)..];
        if (authority.Split('@') is not [string credentials, string endpoint] ||
            credentials.Split(':') is not [string user, string password] ||
            user.Length == 0 || password.Length == 0)
        {
            throw Invalid();
        }

        int separator = endpoint.LastIndexOf(':');
        if (separator <= 0 ||
            !int.TryParse(endpoint.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            port is < 1 or > 65535)
        {
            throw Invalid();
        }

        string host = endpoint[..separator];
        IPAddress? ip = ParseHost(ref host);
        byte[] userBytes = Decode(user);
        byte[] passwordBytes = Decode(password);
        if (!tls && (ip is null || !IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)))
        {
            throw new RedisProblem("NotEncrypted", "Plain Redis connections require a numeric loopback address.");
        }

        return new(host, port, ip, tls, userBytes, passwordBytes);
    }

    internal async ValueTask<RedisConnection> ConnectAsync(CancellationToken cancellationToken)
    {
        var transport = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await using CancellationTokenRegistration abort = cancellationToken.UnsafeRegister(
            static state => ((Socket)state!).Dispose(), transport);
        Stream? stream = null;
        string? untrusted = null;
        try
        {
            if (ip is null)
            {
                await transport.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await transport.ConnectAsync(ip, port, cancellationToken).ConfigureAwait(false);
            }

            var network = new RedisNetworkStream(transport, tls);
            stream = network;
            if (tls)
            {
                var encrypted = new SslStream(stream, leaveInnerStreamOpen: false);
                stream = encrypted;
                await encrypted.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.Online,
                    RemoteCertificateValidationCallback = (_, _, chain, errors) =>
                    {
                        untrusted = Untrusted(chain, errors);
                        return errors == SslPolicyErrors.None;
                    },
                }, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new RedisConnection(stream, network);
        }
        catch (Exception error)
        {
            transport.Dispose();
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            if (error is AuthenticationException && untrusted is { } reason)
            {
                throw new RedisProblem("NotEncrypted", reason);
            }

            throw;
        }
    }

    private static string? Untrusted(X509Chain? chain, SslPolicyErrors errors)
    {
        X509ChainStatusFlags found = X509ChainStatusFlags.NoError;
        foreach (X509ChainStatus status in chain?.ChainStatus ?? [])
        {
            found |= status.Status;
        }

        return errors switch
        {
            SslPolicyErrors.None => null,
            _ when errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) => "Redis sent no certificate.",
            _ when errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) => "The Redis certificate belongs to another host name.",
            _ when found.HasFlag(X509ChainStatusFlags.Revoked) => "The Redis certificate was withdrawn by its issuer.",
            _ when found.HasFlag(X509ChainStatusFlags.NotTimeValid) => "The Redis certificate is expired or not valid yet.",
            _ when (found & (X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain)) != 0 =>
                "This computer does not trust the issuer of the Redis certificate.",
            _ when (found & (X509ChainStatusFlags.RevocationStatusUnknown | X509ChainStatusFlags.OfflineRevocation)) != 0 =>
                "Agni could not check whether the Redis certificate was withdrawn. Its issuer must offer a reachable withdrawal list (CRL or OCSP).",
            _ => "The Redis certificate is not trusted.",
        };
    }

    private static IPAddress? ParseHost(ref string host)
    {
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
            if (!host.Contains('%') && IPAddress.TryParse(host, out IPAddress? ipv6) &&
                ipv6.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return ipv6;
            }

            throw Invalid();
        }

        if (IPAddress.TryParse(host, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
            host.Equals(ip.ToString(), StringComparison.Ordinal))
        {
            return ip;
        }

        if (host.Length > 253 || Uri.CheckHostName(host) != UriHostNameType.Dns ||
            host.Split('.').Any(static label => label.Length is < 1 or > 63 || label.StartsWith('-') ||
                label.EndsWith('-') || label.Any(static character => !char.IsAsciiLetterOrDigit(character) && character != '-')))
        {
            throw Invalid();
        }

        return null;
    }

    private static byte[] Decode(string encoded)
    {
        byte[] bytes = new byte[encoded.Length];
        int length = 0;
        for (int index = 0; index < encoded.Length; index++)
        {
            char character = encoded[index];
            if (character == '%' && index + 2 < encoded.Length &&
                byte.TryParse(encoded.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte escaped))
            {
                bytes[length++] = escaped;
                index += 2;
            }
            else if (char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~' or '!' or '$' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or ';' or '=')
            {
                bytes[length++] = (byte)character;
            }
            else
            {
                throw Invalid();
            }
        }

        try
        {
            _ = RedisWire.Utf8.GetCharCount(bytes.AsSpan(0, length));
        }
        catch (DecoderFallbackException)
        {
            throw Invalid();
        }

        return bytes[..length];
    }

    private static RedisProblem Invalid() => new("NoAddress", "REDIS_URL must contain a supported Redis scheme, credentials, host and port.");
}
