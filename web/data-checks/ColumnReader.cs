using System.Buffers;
using System.Data.Common;
using System.Text;

namespace AgniWeb.Data.Checks;

internal static class ColumnReader
{
    internal static async Task<string> ReadTextAsync(
        DbDataReader reader, int ordinal, int mostScalars, int mostBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentOutOfRangeException.ThrowIfNegative(mostScalars);
        ArgumentOutOfRangeException.ThrowIfNegative(mostBytes);
        cancellationToken.ThrowIfCancellationRequested();

        using TextReader source = reader.GetTextReader(ordinal);
        var text = new StringBuilder();
        var buffer = new char[1024];
        int pending = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(buffer.Length - pending, Math.Max(1, Math.Min(mostScalars, mostBytes)));
            int read = await source.ReadAsync(buffer.AsMemory(pending, count), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0)
            {
                if (pending != 0)
                {
                    throw new InvalidDataException("Incomplete UTF-16 surrogate pair.");
                }
                return text.ToString();
            }

            int end = pending + read;
            int offset = 0;
            while (offset < end)
            {
                OperationStatus status = Rune.DecodeFromUtf16(
                    buffer.AsSpan(offset, end - offset), out Rune scalar, out int consumed);
                if (status == OperationStatus.NeedMoreData)
                {
                    break;
                }
                if (status != OperationStatus.Done || scalar.Value == 0)
                {
                    throw new InvalidDataException("Column contains invalid UTF-16 or NUL.");
                }
                if (mostScalars == 0 || scalar.Utf8SequenceLength > mostBytes)
                {
                    throw new InvalidDataException("Column exceeds the scalar or UTF-8 byte limit.");
                }

                mostScalars--;
                mostBytes -= scalar.Utf8SequenceLength;
                offset += consumed;
            }

            text.Append(buffer, 0, offset);
            pending = end - offset;
            if (pending != 0)
            {
                buffer[0] = buffer[offset];
            }
        }
    }
}
