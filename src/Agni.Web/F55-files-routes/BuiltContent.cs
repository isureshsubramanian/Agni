using System.Buffers;
using System.Security.Cryptography;
using Agni.Runtime;

namespace Agni.Web;

internal sealed class BuiltContent(FileStream content, StaticFile file) : IDisposable
{
    private const int HashLength = 2 * SHA256.HashSizeInBytes;

    private readonly byte[] _part = ArrayPool<byte>.Shared.Rent(WebStaticFile.PartSize);
    private long _loaded = -1;
    private int _count;
    private long _at;

    public async Task<bool> StartAtAsync(long position, CancellationToken token)
    {
        _at = position;
        return content.Length == file.Length && await LoadAsync(token).ConfigureAwait(false);
    }

    public async ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken token)
    {
        if (!await LoadAsync(token).ConfigureAwait(false))
        {
            throw StaticFileWriter.Changed(file);
        }

        int from = (int)(_at % WebStaticFile.PartSize);
        int count = Math.Min(target.Length, _count - from);
        _part.AsSpan(from, count).CopyTo(target.Span);
        _at += count;
        return count;
    }

    public void Dispose() => ArrayPool<byte>.Shared.Return(_part);

    private async ValueTask<bool> LoadAsync(CancellationToken token)
    {
        long part = _at / WebStaticFile.PartSize;
        if (part == _loaded)
        {
            return true;
        }

        _loaded = -1;
        content.Position = part * WebStaticFile.PartSize;
        _count = await content.ReadAtLeastAsync(_part.AsMemory(0, WebStaticFile.PartSize), WebStaticFile.PartSize, throwOnEndOfStream: false, token).ConfigureAwait(false);
        string expected = file.Parts.Length == 0 ? file.Hash! : file.Parts.Substring((int)part * HashLength, HashLength);
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(_part.AsSpan(0, _count))), expected, StringComparison.Ordinal))
        {
            return false;
        }

        _loaded = part;
        return true;
    }
}
