using System.Buffers.Text;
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
        await WriteAsync(Frame("AUTH"u8.ToArray(), address.User, address.Password), cancellationToken).ConfigureAwait(false);
        await StatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string?> ReadGetAsync(CancellationToken cancellationToken)
    {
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

    internal Task ReadSetAsync(CancellationToken cancellationToken) => StatusAsync("OK"u8.ToArray(), cancellationToken);

    internal async Task ReadRemoveAsync(CancellationToken cancellationToken)
    {
        await HeaderAsync((byte)':', cancellationToken).ConfigureAwait(false);
        if (Number() is not (0 or 1))
        {
            throw RedisProblem.Protocol();
        }

        EndReply();
    }

    internal async Task<AddReply> ReadAddAsync(CancellationToken cancellationToken)
    {
        await QueueStatusAsync("OK"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        await QueueStatusAsync("QUEUED"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        await QueueStatusAsync("QUEUED"u8.ToArray(), cancellationToken).ConfigureAwait(false);

        if (await LineAsync(cancellationToken).ConfigureAwait(false) != '*' || Number() != 2)
        {
            throw RedisProblem.Protocol();
        }

        byte set = await LineAsync(cancellationToken).ConfigureAwait(false);
        bool setRefused = set == '-';
        if (!setRefused && !(set == '+' && LineEquals("OK"u8)) && !(set == '$' && Number() == -1))
        {
            throw RedisProblem.Protocol();
        }

        byte incrementKind = await LineAsync(cancellationToken).ConfigureAwait(false);
        var result = incrementKind switch
        {
            (byte)':' => new AddReply(Number(), setRefused, !setRefused),
            (byte)'-' => new AddReply(0, true, !setRefused &&
                (LineEquals("ERR value is not an integer or out of range"u8) ||
                 LineEquals("ERR increment or decrement would overflow"u8))),
            _ => throw RedisProblem.Protocol(),
        };
        EndReply();
        return result;
    }

    internal readonly record struct AddReply(long Value, bool Refused, bool Reusable);

    private int LineLength { get; set; }

    internal static byte[] Decimal(long value)
    {
        Span<byte> digits = stackalloc byte[20];
        _ = Utf8Formatter.TryFormat(value, digits, out int written);
        return digits[..written].ToArray();
    }

    internal static ReadOnlyMemory<byte> Frame(params byte[][] parts)
    {
        using var frame = new MemoryStream();
        WriteFrame(frame, parts);
        return frame.GetBuffer().AsMemory(0, (int)frame.Length);
    }

    internal static ReadOnlyMemory<byte> AddBlock(byte[] key, long increment, long seconds)
    {
        using var block = new MemoryStream();
        WriteFrame(block, ["MULTI"u8.ToArray()]);
        WriteFrame(block, ["SET"u8.ToArray(), key, "0"u8.ToArray(), "EX"u8.ToArray(), Decimal(seconds), "NX"u8.ToArray()]);
        WriteFrame(block, ["INCRBY"u8.ToArray(), key, Decimal(increment)]);
        WriteFrame(block, ["EXEC"u8.ToArray()]);
        return block.GetBuffer().AsMemory(0, (int)block.Length);
    }

    internal ValueTask WriteAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return stream.WriteAsync(frame, cancellationToken);
    }

    private static void WriteFrame(MemoryStream frame, byte[][] parts)
    {
        WriteLength(frame, (byte)'*', parts.Length);
        foreach (byte[] part in parts)
        {
            WriteLength(frame, (byte)'$', part.Length);
            frame.Write(part);
            frame.Write("\r\n"u8);
        }
    }

    private static void WriteLength(MemoryStream frame, byte prefix, int length)
    {
        Span<byte> digits = stackalloc byte[11];
        _ = Utf8Formatter.TryFormat(length, digits, out int written);
        frame.WriteByte(prefix);
        frame.Write(digits[..written]);
        frame.Write("\r\n"u8);
    }

    private async Task StatusAsync(byte[] expected, CancellationToken cancellationToken)
    {
        await HeaderAsync((byte)'+', cancellationToken).ConfigureAwait(false);
        if (!LineEquals(expected))
        {
            throw RedisProblem.Protocol();
        }

        EndReply();
    }

    private async Task QueueStatusAsync(byte[] expected, CancellationToken cancellationToken)
    {
        byte kind = await LineAsync(cancellationToken).ConfigureAwait(false);
        if (kind == '-')
        {
            throw RedisProblem.Refused();
        }

        if (kind != '+' || !LineEquals(expected))
        {
            throw RedisProblem.Protocol();
        }
    }

    private bool LineEquals(ReadOnlySpan<byte> expected) => _line.AsSpan(0, LineLength).SequenceEqual(expected);

    private async Task HeaderAsync(byte expected, CancellationToken cancellationToken)
    {
        byte kind = await LineAsync(cancellationToken).ConfigureAwait(false);
        if (kind == '-')
        {
            EndReply();
            ReadOnlySpan<byte> error = _line.AsSpan(0, LineLength);
            if (error.StartsWith("NOPERM "u8))
            {
                throw new RedisProblem("NotAllowed", "Redis did not authorize the operation.");
            }

            if (error.StartsWith("WRONGPASS "u8) || error.StartsWith("NOAUTH "u8))
            {
                throw new RedisProblem("CannotConnect", "Redis sign-in failed.");
            }

            throw RedisProblem.Refused();
        }

        if (kind != expected)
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
            if (length == 0)
            {
                throw RedisProblem.Protocol();
            }

            try
            {
                _ = Utf8.GetCharCount(_line.AsSpan(0, length));
            }
            catch (DecoderFallbackException)
            {
                throw RedisProblem.Protocol();
            }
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
