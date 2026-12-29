using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed record ProgramMessage(string Method, string Path, string Action, string ContentDigest,
    string SignatureInput, string Signature, ReadOnlyMemory<byte> Content)
{
    public override string ToString() => nameof(ProgramMessage);
}

internal sealed record ProgramSignature(string KeyId, string Number, long Created)
{
    private const string Components = "(\"@method\" \"@target-uri\" \"agni-action\" \"content-digest\")";
    private const string Start = "agni=" + Components + ";created=";
    private const string Algorithm = ";alg=\"ecdsa-p256-sha256\"";
    private const int Seconds = 300;

    internal long End => Created + Seconds;
    internal bool Current(long now) => Created <= now && now < End;

    internal static ProgramSignature? Parse(string value)
    {
        if (value is not { Length: > 0 and <= 320 } || !value.StartsWith(Start, StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = value[Start.Length..].Split(';');
        if (parts.Length != 4 || parts[0].Length is < 1 or > 12
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long created)
            || parts[1] is not { Length: 40 } || parts[2] is not { Length: 53 })
        {
            return null;
        }

        string number = parts[1][7..^1];
        string key = parts[2][7..^1];
        if (!Guid.TryParseExact(number, "N", out Guid id) || id == Guid.Empty || id.ToString("N") != number
            || !ProgramRegistration.ValidId(key))
        {
            return null;
        }

        string canonical = Start + created.ToString(CultureInfo.InvariantCulture)
            + $";nonce=\"{number}\";keyid=\"{key}\"" + Algorithm;
        return value == canonical ? new(key, number, created) : null;
    }

    internal static bool Supported(ECDsa? key) =>
        key?.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value;

    internal bool Verify(ProgramMessage message, string origin, ProgramRegistration registration)
    {
        if (KeyId != registration.KeyId || registration.Issued is not { } issued || Created < issued.ToUnixTimeSeconds()
            || message.Signature is not { Length: 95 } signature || !signature.StartsWith("agni=:", StringComparison.Ordinal)
            || signature[^1] != ':' || message.ContentDigest is not { Length: 54 }
            || message.ContentDigest != "sha-256=:" + Convert.ToBase64String(SHA256.HashData(message.Content.Span)) + ":")
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[64];
        if (!Convert.TryFromBase64Chars(signature.AsSpan(6, 88), bytes, out int length) || length != bytes.Length
            || signature != "agni=:" + Convert.ToBase64String(bytes) + ":")
        {
            return false;
        }

        string text = $"\"@method\": {message.Method}\n\"@target-uri\": {origin}{message.Path}\n"
            + $"\"agni-action\": {message.Action}\n\"content-digest\": {message.ContentDigest}\n"
            + $"\"@signature-params\": {message.SignatureInput[5..]}";
        try
        {
            using ECDsa key = ECDsa.Create();
            ReadOnlySpan<byte> material = registration.Permissions.PublicKeyInfo;
            key.ImportSubjectPublicKeyInfo(material, out int consumed);
            return consumed == material.Length && Supported(key) && key.VerifyData(Encoding.ASCII.GetBytes(text), bytes,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
