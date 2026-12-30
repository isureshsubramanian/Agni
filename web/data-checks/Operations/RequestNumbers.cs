using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using AgniWeb.Front;
using Microsoft.AspNetCore.DataProtection;

namespace AgniWeb.Data.Checks;

internal sealed class RequestNumbers(IDataProtectionProvider provider, Guid application, OperationStore.Operation operation, TimeProvider clock)
{
    private const int PayloadBytes = 24;
    private const int MaximumBytes = 2048;

    private IDataProtector ForPerson(long person) => provider.CreateProtector(
        FormattableString.Invariant($"AgniWeb.Request.v1/{application:N}/{operation.Id:N}/{operation.Retention.Ticks}/{operation.MostBytes}/{person}"));

    internal string? Issue(long person)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (person <= 0 || application == Guid.Empty || operation.Id == Guid.Empty || operation.MostBytes is < 0 or > Frame.Most
            || SavedLifetime.End(now, operation.Retention, now) is null)
        {
            return null;
        }

        byte[] payload = new byte[PayloadBytes];
        Guid.NewGuid().TryWriteBytes(payload);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(16), now.ToUnixTimeMilliseconds());
        byte[] value = ForPerson(person).Protect(payload);
        return value.Length is > 0 and <= MaximumBytes ? Base64Url.EncodeToString(value) : null;
    }

    internal OperationStore.VerifiedRequest? Verify(long person, string? ticket)
    {
        if (person <= 0 || string.IsNullOrEmpty(ticket) || ticket.Length > Base64Url.GetEncodedLength(MaximumBytes))
        {
            return null;
        }

        Span<byte> buffer = stackalloc byte[MaximumBytes];
        if (!CookieAlphabet.TryDecodeBase64Url(ticket, buffer, out int length) || Base64Url.EncodeToString(buffer[..length]) != ticket)
        {
            return null;
        }

        try
        {
            byte[] payload = ForPerson(person).Unprotect(buffer[..length].ToArray());
            if (payload.Length != PayloadBytes)
            {
                return null;
            }

            Guid number = new(payload.AsSpan(0, 16));
            var issued = DateTimeOffset.FromUnixTimeMilliseconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(16)));
            return number != Guid.Empty && SavedLifetime.End(issued, operation.Retention, clock.GetUtcNow()) is not null
                ? new(person, number, issued) : null;
        }
        catch (Exception error) when (error is CryptographicException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
