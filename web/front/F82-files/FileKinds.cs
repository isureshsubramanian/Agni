using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace AgniWeb.Front;

internal enum FileKind
{
    Unknown, Png, Jpeg, Gif, Webp, Pdf, Text
}

internal readonly record struct KindResult(FileKind Kind, string Reason);

internal static partial class FileKinds
{
    private static readonly byte[][] Signatures =
    [
        [137, 80, 78, 71, 13, 10, 26, 10], [255, 216, 255], "GIF87a"u8.ToArray(), "GIF89a"u8.ToArray(),
        "%PDF-"u8.ToArray(), "RIFF"u8.ToArray()
    ];

    private static readonly byte[][] Markup =
    [
        "<!doctype"u8.ToArray(), "<?xml"u8.ToArray(), "<html"u8.ToArray(), "<svg"u8.ToArray(), "<script"u8.ToArray(),
        "<iframe"u8.ToArray(), "<object"u8.ToArray(), "<embed"u8.ToArray(), "<img"u8.ToArray(), "<style"u8.ToArray(),
        "<link"u8.ToArray(), "<body"u8.ToArray(), "<meta"u8.ToArray(), "<form"u8.ToArray()
    ];

    internal static async Task<KindResult> ReadAsync(Stream stream, long limit, CancellationToken cancellationToken)
    {
        if (limit < 0)
        {
            return new(FileKind.Unknown, "The file size limit is invalid.");
        }

        Reader reader = new(stream, limit);
        try
        {
            ReadOnlyMemory<byte> start = await reader.PeekAsync(12, cancellationToken);
            FileKind kind;
            bool valid;
            if (start.Span.StartsWith(Signatures[0]))
            {
                kind = FileKind.Png;
                valid = await PngAsync(reader, cancellationToken);
            }
            else if (start.Span.StartsWith(Signatures[1]))
            {
                kind = FileKind.Jpeg;
                valid = await JpegAsync(reader, cancellationToken);
            }
            else if (start.Span.StartsWith(Signatures[2]) || start.Span.StartsWith(Signatures[3]))
            {
                kind = FileKind.Gif;
                valid = await GifAsync(reader, cancellationToken);
            }
            else if (IsWebp(start.Span))
            {
                kind = FileKind.Webp;
                valid = await WebpAsync(reader, cancellationToken);
            }
            else if (start.Span.StartsWith(Signatures[4]))
            {
                kind = FileKind.Pdf;
                valid = await PdfAsync(reader, cancellationToken);
            }
            else
            {
                kind = FileKind.Text;
                valid = await TextAsync(reader, cancellationToken);
            }

            if (!valid || !(await reader.PeekAsync(1, cancellationToken)).IsEmpty)
            {
                return new(FileKind.Unknown, "The file has an invalid ending or an unsupported structure.");
            }

            if (reader.Active)
            {
                return new(FileKind.Unknown, "The file contains markup that may run in a browser.");
            }

            return reader.Mixed
                ? new(FileKind.Unknown, "The file contains signs of more than one kind of data.")
                : new(kind, "");
        }
        catch (BadFileException problem)
        {
            return new(FileKind.Unknown, problem.Message);
        }
        catch (EndOfStreamException)
        {
            return new(FileKind.Unknown, "The file ended before its data was complete.");
        }
        catch (Exception problem) when (problem is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(FileKind.Unknown, "The file could not be read. Check it and try again.");
        }
    }

    private static bool IsWebp(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8);

    private static async Task<bool> TextAsync(Reader reader, CancellationToken cancellationToken)
    {
        if ((await reader.PeekAsync(3, cancellationToken)).Span.StartsWith("\uFEFF"u8))
        {
            reader.Advance(3);
        }

        while (true)
        {
            ReadOnlyMemory<byte> bytes = await reader.PeekAsync(4, cancellationToken);
            if (bytes.IsEmpty)
            {
                return true;
            }

            if (Rune.DecodeFromUtf8(bytes.Span, out Rune value, out int used) != OperationStatus.Done
                || (Rune.GetUnicodeCategory(value) is UnicodeCategory.Control && value.Value is not (9 or 10 or 13))
                || value.Value is 0xfeff)
            {
                return false;
            }

            if (value.Value == '<' && bytes.Length >= 2 && (char.IsAsciiLetter((char)bytes.Span[1]) || bytes.Span[1] is (byte)'!' or (byte)'?' or (byte)'/'))
            {
                throw new BadFileException("The file contains markup that may run in a browser.");
            }

            reader.Advance(used);
        }
    }

    private static uint Big(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);

    private static uint Little(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static bool HasMarkup(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            int at = bytes.IndexOf((byte)'<');
            if (at < 0)
            {
                break;
            }

            bytes = bytes[at..];
            foreach (byte[] tag in Markup)
            {
                if (bytes.Length <= tag.Length || bytes[tag.Length] is not (9 or 10 or 12 or 13 or 32 or (byte)'>' or (byte)'/'))
                {
                    continue;
                }

                int i = 1;
                while (i < tag.Length && (bytes[i] == tag[i]
                    || (bytes[i] is >= (byte)'A' and <= (byte)'Z' && bytes[i] + 32 == tag[i])))
                {
                    i++;
                }

                if (i == tag.Length)
                {
                    return true;
                }
            }

            bytes = bytes[1..];
        }

        return false;
    }

    private sealed class BadFileException(string message) : Exception(message);

    private sealed class Reader(Stream stream, long limit)
    {
        private const int BlockSize = 8192;
        private const int Overlap = 11;
        private readonly byte[] buffer = new byte[BlockSize];
        private readonly byte[] scan = new byte[BlockSize + Overlap];
        private int start;
        private int end;
        private int previous;
        private long total;
        private bool done;

        internal long Position { get; private set; }
        internal bool Mixed { get; private set; }
        internal bool Active { get; private set; }

        internal void Advance(int count)
        {
            start += count;
            Position += count;
        }

        internal async ValueTask<ReadOnlyMemory<byte>> PeekAsync(int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (end - start < count && !done)
            {
                buffer.AsSpan(start, end - start).CopyTo(buffer);
                end -= start;
                start = 0;
                while (end < count && !done)
                {
                    long left = limit - total;
                    int ask = left >= buffer.Length - end ? buffer.Length - end : (int)left + 1;
                    int read = await stream.ReadAsync(buffer.AsMemory(end, ask), cancellationToken);
                    if (read > left)
                    {
                        throw new BadFileException("The file is over the size limit. Send a smaller file.");
                    }

                    done = read == 0;
                    if (read > 0)
                    {
                        Track(buffer.AsSpan(end, read));
                        total += read;
                        end += read;
                    }
                }
            }

            return buffer.AsMemory(start, Math.Min(count, end - start));
        }

        internal async ValueTask<ReadOnlyMemory<byte>> TakeAsync(int count, CancellationToken cancellationToken)
        {
            ReadOnlyMemory<byte> bytes = await PeekAsync(count, cancellationToken);
            if (bytes.Length < count)
            {
                throw new EndOfStreamException("The file ended before its data was complete.");
            }

            Advance(count);
            return bytes;
        }

        internal async ValueTask<int> ByteAsync(CancellationToken cancellationToken) =>
            (await TakeAsync(1, cancellationToken)).Span[0];

        internal async ValueTask SkipAsync(long count, CancellationToken cancellationToken)
        {
            while (count > 0)
            {
                int part = (int)Math.Min(BlockSize, count);
                await TakeAsync(part, cancellationToken);
                count -= part;
            }
        }

        private void Track(ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(scan.AsSpan(previous));
            ReadOnlySpan<byte> data = scan.AsSpan(0, previous + bytes.Length);
            int first = total == previous ? 1 : 0;
            foreach (byte[] magic in Signatures)
            {
                int width = magic == Signatures[^1] ? 12 : magic.Length;
                int from = Math.Max(first, previous - width + 1);
                while (data.Length - from >= width)
                {
                    int at = data[from..].IndexOf(magic);
                    if (at < 0 || data.Length - from - at < width)
                    {
                        break;
                    }

                    if (width != 12 || IsWebp(data[(from + at)..]))
                    {
                        Mixed = true;
                        break;
                    }

                    from += at + 1;
                }
            }

            Active |= HasMarkup(data);
            previous = Math.Min(Overlap, data.Length);
            data[^previous..].CopyTo(scan);
        }
    }
}
