using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Agni.Redis;

internal sealed class RedisWire(Stream stream)
{
    internal const int MaxValueBytes = 1024 * 1024;
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly byte[] _buffer = new byte[8192];
    private readonly byte[] _line = new byte[512];
    private int _position;
    private int _end;

    internal async Task SignInAsync(RedisAddress address, CancellationToken cancellationToken)
    {
        await SendAsync(cancellationToken, "AUTH"u8.ToArray(), address.User, address.Password).ConfigureAwait(false);
        await StatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string?> GetAsync(byte[] key, CancellationToken cancellationToken)
    {
        await SendAsync(cancellationToken, "GET"u8.ToArray(), key).ConfigureAwait(false);
        await HeaderAsync((byte)'$', cancellationToken).ConfigureAwait(false);
        long size = Number();
        if (size == -1)
        {
            EndReply();
            return null;
        }

        if (size is < 0 or > MaxValueBytes)
        {
            throw RedisProblem.Protocol();
        }

        byte[] text = new byte[(int)size];
        await CopyAsync(text, cancellationToken).ConfigureAwait(false);
        await EndingAsync(cancellationToken).ConfigureAwait(false);
        EndReply();
        try
        {
            return Utf8.GetString(text);
        }
        catch (DecoderFallbackException)
        {
            throw RedisProblem.Protocol();
        }
    }

    internal async Task SetAsync(byte[] key, byte[] value, long seconds, CancellationToken cancellationToken)
    {
        await SendAsync(cancellationToken, "SET"u8.ToArray(), key, value, "EX"u8.ToArray(), Decimal(seconds)).ConfigureAwait(false);
        await StatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    internal async Task RemoveAsync(byte[] key, CancellationToken cancellationToken)
    {
        await SendAsync(cancellationToken, "DEL"u8.ToArray(), key).ConfigureAwait(false);
        await HeaderAsync((byte)':', cancellationToken).ConfigureAwait(false);
        if (Number() is not (0 or 1))
        {
            throw RedisProblem.Protocol();
        }

        EndReply();
    }

    internal async Task<long> AddAsync(byte[] key, long increment, long seconds, CancellationToken cancellationToken)
    {
        await SendAsync(cancellationToken, "WATCH"u8.ToArray(), key).ConfigureAwait(false);
        await StatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        string? before = await GetAsync(key, cancellationToken).ConfigureAwait(false);
        long previous = 0;
        if (before is not null &&
            (!long.TryParse(before, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out previous) ||
                !before.Equals(previous.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
        {
            throw RedisProblem.Refused();
        }

        long after;
        try
        {
            after = checked(previous + increment);
        }
        catch (OverflowException)
        {
            throw RedisProblem.Refused();
        }

        await SendAsync(cancellationToken, "MULTI"u8.ToArray()).ConfigureAwait(false);
        await StatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        byte[] value = Decimal(after);
        byte[][] set = before is null
            ? ["SET"u8.ToArray(), key, value, "EX"u8.ToArray(), Decimal(seconds), "NX"u8.ToArray()]
            : ["SET"u8.ToArray(), key, value, "KEEPTTL"u8.ToArray(), "XX"u8.ToArray()];
        await SendAsync(cancellationToken, set).ConfigureAwait(false);
        await StatusAsync("QUEUED"u8.ToArray(), cancellationToken).ConfigureAwait(false);

        await SendAsync(cancellationToken, "EXEC"u8.ToArray()).ConfigureAwait(false);
        await HeaderAsync((byte)'*', cancellationToken).ConfigureAwait(false);
        long entries = Number();
        if (entries == -1)
        {
            EndReply();
            throw RedisProblem.Blocked();
        }

        if (entries != 1)
        {
            throw RedisProblem.Protocol();
        }

        byte kind = await LineAsync(cancellationToken).ConfigureAwait(false);
        if (kind == '$' && Number() == -1)
        {
            EndReply();
            throw RedisProblem.Blocked();
        }

        RequireStatus(kind, "OK"u8);
        return after;
    }

    private int LineLength { get; set; }

    private static byte[] Decimal(long value) => Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture));

    private async Task SendAsync(CancellationToken cancellationToken, params byte[][] parts)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var frame = new MemoryStream();
        WriteLength(frame, (byte)'*', parts.Length);
        foreach (byte[] part in parts)
        {
            WriteLength(frame, (byte)'$', part.Length);
            frame.Write(part);
            frame.Write("\r\n"u8);
        }

        await stream.WriteAsync(frame.GetBuffer().AsMemory(0, (int)frame.Length), cancellationToken).ConfigureAwait(false);
    }

    private static void WriteLength(MemoryStream frame, byte prefix, int length)
    {
        Span<byte> digits = stackalloc byte[11];
        _ = Utf8Formatter.TryFormat(length, digits, out int written);
        frame.WriteByte(prefix);
        frame.Write(digits[..written]);
        frame.Write("\r\n"u8);
    }

    private async Task StatusAsync(byte[] expected, CancellationToken cancellationToken) =>
        RequireStatus(await LineAsync(cancellationToken).ConfigureAwait(false), expected);

    private void RequireStatus(byte kind, ReadOnlySpan<byte> expected)
    {
        if (kind != '+' || !_line.AsSpan(0, LineLength).SequenceEqual(expected))
        {
            throw RedisProblem.Protocol();
        }

        EndReply();
    }

    private async Task HeaderAsync(byte expected, CancellationToken cancellationToken)
    {
        if (await LineAsync(cancellationToken).ConfigureAwait(false) != expected)
        {
            throw RedisProblem.Protocol();
        }
    }

    private long Number()
    {
        ReadOnlySpan<byte> digits = _line.AsSpan(0, LineLength);
        if (digits.IsEmpty || digits[0] == '+' || !Utf8Parser.TryParse(digits, out long result, out int used) || used != digits.Length ||
            (digits.Length > 1 && digits[0] == '0') || (digits.Length > 1 && digits[0] == '-' && digits[1] == '0'))
        {
            throw RedisProblem.Protocol();
        }

        return result;
    }

    private async ValueTask<byte> LineAsync(CancellationToken cancellationToken)
    {
        byte kind = await ByteAsync(cancellationToken).ConfigureAwait(false);
        int length = 0;
        while (true)
        {
            byte next = await ByteAsync(cancellationToken).ConfigureAwait(false);
            if (next == '\r')
            {
                if (await ByteAsync(cancellationToken).ConfigureAwait(false) != '\n')
                {
                    throw RedisProblem.Protocol();
                }

                break;
            }

            if (next == '\n' || length == _line.Length)
            {
                throw RedisProblem.Protocol();
            }

            _line[length++] = next;
        }

        LineLength = length;
        if (kind == '-')
        {
            EndReply();
            try
            {
                _ = Utf8.GetCharCount(_line.AsSpan(0, length));
            }
            catch (DecoderFallbackException)
            {
                throw RedisProblem.Protocol();
            }

            if (_line.AsSpan(0, length).StartsWith("NOPERM "u8))
            {
                throw new RedisProblem("NotAllowed", "Redis did not authorize the operation.");
            }

            if (_line.AsSpan(0, length).StartsWith("WRONGPASS "u8) || _line.AsSpan(0, length).StartsWith("NOAUTH "u8))
            {
                throw new RedisProblem("CannotConnect", "Redis sign-in failed.");
            }

            throw RedisProblem.Refused();
        }

        return kind;
    }

    private void EndReply()
    {
        if (_position != _end)
        {
            throw RedisProblem.Protocol();
        }
    }

    private async Task EndingAsync(CancellationToken cancellationToken)
    {
        if (await ByteAsync(cancellationToken).ConfigureAwait(false) != '\r' ||
            await ByteAsync(cancellationToken).ConfigureAwait(false) != '\n')
        {
            throw RedisProblem.Protocol();
        }
    }

    private async Task CopyAsync(Memory<byte> target, CancellationToken cancellationToken)
    {
        while (!target.IsEmpty)
        {
            await FillAsync(cancellationToken).ConfigureAwait(false);
            int count = Math.Min(target.Length, _end - _position);
            _buffer.AsMemory(_position, count).CopyTo(target);
            target = target[count..];
            _position += count;
        }
    }

    private async ValueTask<byte> ByteAsync(CancellationToken cancellationToken)
    {
        await FillAsync(cancellationToken).ConfigureAwait(false);
        return _buffer[_position++];
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_position == _end)
        {
            _end = await stream.ReadAsync(_buffer, cancellationToken).ConfigureAwait(false);
            _position = 0;
            if (_end == 0)
            {
                throw RedisProblem.Protocol();
            }
        }
    }
}
