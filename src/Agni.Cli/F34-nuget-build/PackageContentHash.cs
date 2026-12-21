using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Agni.Cli;

internal static class PackageContentHash
{
    public const string SignatureFile = ".signature.p7s";

    private const uint EndSignature = 0x06054b50;

    private const uint CentralSignature = 0x02014b50;

    private const uint Zip64LocatorSignature = 0x07064b50;

    private const int EndSize = 22;

    private const int CentralFixedSize = 46;

    private const int OffsetField = 42;

    private const int ChunkSize = 81920;

    public static async Task<string> ComputeAsync(string path, CancellationToken cancellationToken)
    {
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous);
        long length = RandomAccess.GetLength(file);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        Layout? layout = await ReadLayoutAsync(file, length, cancellationToken).ConfigureAwait(false);
        if (layout is null)
        {
            await AppendAsync(hash, file, 0, length, cancellationToken).ConfigureAwait(false);
            return Convert.ToBase64String(hash.GetHashAndReset());
        }

        await AppendUnsignedAsync(hash, file, length, layout, cancellationToken).ConfigureAwait(false);
        return Convert.ToBase64String(hash.GetHashAndReset());
    }

    private static async Task AppendUnsignedAsync(IncrementalHash hash, SafeFileHandle file, long length, Layout layout, CancellationToken cancellationToken)
    {
        Record signature = layout.Signature;
        Record[] byOffset = [.. layout.Records.OrderBy(static r => r.LocalOffset)];
        long signatureSize = EntrySize(byOffset, signature, layout.CentralOffset);
        await AppendAsync(hash, file, 0, byOffset[0].LocalOffset, cancellationToken).ConfigureAwait(false);
        foreach (Record record in byOffset.Where(r => !ReferenceEquals(r, signature)))
        {
            await AppendAsync(hash, file, record.LocalOffset, record.LocalOffset + EntrySize(byOffset, record, layout.CentralOffset), cancellationToken).ConfigureAwait(false);
        }

        byte[] number = new byte[4];
        foreach (Record record in layout.Records.Where(r => !ReferenceEquals(r, signature)))
        {
            await AppendAsync(hash, file, record.Position, record.Position + OffsetField, cancellationToken).ConfigureAwait(false);
            long moved = record.LocalOffset > signature.LocalOffset ? record.LocalOffset - signatureSize : record.LocalOffset;
            BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)moved);
            hash.AppendData(number);
            await AppendAsync(hash, file, record.Position + CentralFixedSize, record.Position + record.HeaderSize, cancellationToken).ConfigureAwait(false);
        }

        await AppendAsync(hash, file, layout.EndPosition, layout.EndPosition + 8, cancellationToken).ConfigureAwait(false);
        byte[] end = new byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(end, (ushort)(layout.DiskEntries - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(end.AsSpan(2), (ushort)(layout.Records.Count - 1));
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(4), (uint)(layout.CentralSize - signature.HeaderSize));
        BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(8), (uint)(layout.CentralOffset - signatureSize));
        hash.AppendData(end);
        await AppendAsync(hash, file, layout.EndPosition + 20, length, cancellationToken).ConfigureAwait(false);
    }

    private static long EntrySize(Record[] byOffset, Record record, long centralOffset)
    {
        int index = Array.IndexOf(byOffset, record);
        long next = index + 1 < byOffset.Length ? byOffset[index + 1].LocalOffset : centralOffset;
        return next - record.LocalOffset;
    }

    private static async Task<Layout?> ReadLayoutAsync(SafeFileHandle file, long length, CancellationToken cancellationToken)
    {
        if (length < EndSize)
        {
            return null;
        }

        int tailLength = (int)Math.Min(length, EndSize + ushort.MaxValue);
        byte[] tail = new byte[tailLength];
        long tailStart = length - tailLength;
        if (!await ReadExactlyAsync(file, tail, tailStart, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        int end = -1;
        for (int i = tailLength - EndSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndSignature
                && i + EndSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tailLength)
            {
                end = i;
                break;
            }
        }

        if (end < 0 || (end >= 20 && BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end - 20)) == Zip64LocatorSignature))
        {
            return null;
        }

        ReadOnlySpan<byte> record = tail.AsSpan(end);
        int diskEntries = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]);
        int totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        long centralSize = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        long centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        long endPosition = tailStart + end;
        if (diskEntries == ushort.MaxValue || totalEntries == ushort.MaxValue || centralSize == uint.MaxValue || centralOffset == uint.MaxValue
            || totalEntries < 2 || diskEntries != totalEntries || centralOffset + centralSize > endPosition)
        {
            return null;
        }

        byte[] central = new byte[centralSize];
        if (!await ReadExactlyAsync(file, central, centralOffset, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var records = new List<Record>();
        Record? signature = null;
        int at = 0;
        while (at < central.Length)
        {
            if (central.Length - at < CentralFixedSize || BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(at)) != CentralSignature)
            {
                return null;
            }

            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(at + 28));
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(at + 30));
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(central.AsSpan(at + 32));
            long localOffset = BinaryPrimitives.ReadUInt32LittleEndian(central.AsSpan(at + OffsetField));
            int headerSize = CentralFixedSize + nameLength + extraLength + commentLength;
            if (central.Length - at < headerSize || localOffset == uint.MaxValue || localOffset >= centralOffset)
            {
                return null;
            }

            var entry = new Record(centralOffset + at, headerSize, localOffset);
            records.Add(entry);
            if (string.Equals(Encoding.UTF8.GetString(central, at + CentralFixedSize, nameLength), SignatureFile, StringComparison.Ordinal))
            {
                if (signature is not null)
                {
                    return null;
                }

                signature = entry;
            }

            at += headerSize;
        }

        if (signature is null || records.Count != totalEntries || records.Select(static r => r.LocalOffset).Distinct().Count() != records.Count)
        {
            return null;
        }

        return new Layout(records, signature, diskEntries, centralSize, centralOffset, endPosition);
    }

    private static async Task<bool> ReadExactlyAsync(SafeFileHandle file, byte[] buffer, long offset, CancellationToken cancellationToken)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int count = await RandomAccess.ReadAsync(file, buffer.AsMemory(read), offset + read, cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return false;
            }

            read += count;
        }

        return true;
    }

    private static async Task AppendAsync(IncrementalHash hash, SafeFileHandle file, long start, long end, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ChunkSize];
        long at = start;
        while (at < end)
        {
            int wanted = (int)Math.Min(buffer.Length, end - at);
            int count = await RandomAccess.ReadAsync(file, buffer.AsMemory(0, wanted), at, cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                throw new IOException("The package file ended before all of it was read.");
            }

            hash.AppendData(buffer, 0, count);
            at += count;
        }
    }

    private sealed record Record(long Position, int HeaderSize, long LocalOffset);

    private sealed record Layout(IReadOnlyList<Record> Records, Record Signature, int DiskEntries, long CentralSize, long CentralOffset, long EndPosition);
}
