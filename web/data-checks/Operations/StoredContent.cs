using System.Security.Cryptography;

namespace AgniWeb.Data.Checks;

internal static class StoredContent
{
    internal static async Task<byte[]?> ReadAsync(
        Stream source,
        int expected,
        int maximum,
        byte[] expectedDigest,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expectedDigest);
        ArgumentOutOfRangeException.ThrowIfNegative(maximum);
        cancellationToken.ThrowIfCancellationRequested();

        if (expected < 0 || expected > maximum || expectedDigest.Length != SHA256.HashSizeInBytes)
        {
            return null;
        }

        var content = new byte[expected];
        var read = await source
            .ReadAtLeastAsync(content, expected, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);

        if (read != expected)
        {
            return null;
        }

        var probe = new byte[1];
        var trailing = await source
            .ReadAsync(probe.AsMemory(), cancellationToken)
            .ConfigureAwait(false);

        if (trailing != 0)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var actualDigest = SHA256.HashData(content);

        return CryptographicOperations.FixedTimeEquals(actualDigest, expectedDigest)
            ? content
            : null;
    }
}
