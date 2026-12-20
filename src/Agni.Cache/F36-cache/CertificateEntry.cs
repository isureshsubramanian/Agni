using System.Security.Cryptography;
using System.Text;
using Agni.Kernel;

namespace Agni.Cache;

internal sealed record CertificateEntry(int Length, byte[] Sha256, byte[] Text)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static CertificateEntry Create(string certificate)
    {
        byte[] text = Utf8.GetBytes(certificate);
        return new CertificateEntry(text.Length, SHA256.HashData(text), text);
    }

    public string? Read()
    {
        if (Text.Length != Length || !SHA256.HashData(Text).AsSpan().SequenceEqual(Sha256))
        {
            return null;
        }

        try
        {
            string certificate = Utf8.GetString(Text);
            return certificate.Length <= ProofKernel.MaxCertificateChars ? certificate : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
