using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AgniWeb.Front;

internal sealed record CertificateLoad(SslStreamCertificateContext Context, byte[] Fingerprint, DateTimeOffset Starts, DateTimeOffset Ends)
{
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    public static CertificateLoad Create(X509Certificate2Collection certificates, byte[] fingerprint, string siteName, DateTimeOffset now)
    {
        X509Certificate2? kept = null;
        try
        {
            X509Certificate2[] withKey = [.. certificates.Cast<X509Certificate2>().Where(static item => item.HasPrivateKey)];
            if (withKey is not [var leaf] || !leaf.MatchesHostname(siteName, allowWildcards: true, allowCommonName: false))
            {
                throw new CryptographicException();
            }

            X509Certificate2Collection rest = [];
            foreach (X509Certificate2 item in certificates)
            {
                if (!ReferenceEquals(item, leaf))
                {
                    rest.Add(item);
                }

                if (!Strong(item) || !Current(item, now))
                {
                    throw new CryptographicException();
                }
            }

            using X509Chain chain = new();
            chain.ChainPolicy.DisableCertificateDownloads = true;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
            chain.ChainPolicy.VerificationTime = now.UtcDateTime;
            chain.ChainPolicy.ApplicationPolicy.Add(new Oid(ServerAuthentication));
            chain.ChainPolicy.ExtraStore.AddRange(rest);
            if (!chain.Build(leaf) || leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(static value => value.CertificateAuthority)
                || leaf.Extensions.OfType<X509KeyUsageExtension>().Any(static value => !value.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature)))
            {
                throw new CryptographicException();
            }

            SslStreamCertificateContext context = SslStreamCertificateContext.Create(leaf, rest, offline: true);
            DateTimeOffset starts = leaf.NotBefore.ToUniversalTime();
            DateTimeOffset ends = leaf.NotAfter.ToUniversalTime();
            foreach (X509Certificate2 item in context.IntermediateCertificates)
            {
                if (!Strong(item) || !Current(item, now))
                {
                    throw new CryptographicException();
                }

                DateTimeOffset start = item.NotBefore.ToUniversalTime();
                DateTimeOffset end = item.NotAfter.ToUniversalTime();
                starts = start > starts ? start : starts;
                ends = end < ends ? end : ends;
            }

            kept = leaf;
            return new(context, fingerprint, starts, ends);
        }
        finally
        {
            foreach (X509Certificate2 item in certificates)
            {
                if (!ReferenceEquals(item, kept))
                {
                    item.Dispose();
                }
            }
        }
    }

    private static bool Current(X509Certificate2 item, DateTimeOffset now) =>
        item.NotBefore.ToUniversalTime() <= now && now < item.NotAfter.ToUniversalTime();

    private static bool Strong(X509Certificate2 item)
    {
        if (item.SignatureAlgorithm.Value is not (
            "1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13"
            or "1.2.840.10045.4.3.2" or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4"))
        {
            return false;
        }

        using RSA? rsa = item.GetRSAPublicKey();
        using ECDsa? ec = item.GetECDsaPublicKey();
        return rsa is { KeySize: >= 2048 } || ec is { KeySize: >= 256 };
    }
}
