namespace AgniWeb;

public static class TaggedFrame
{
    public const int TagBytes = 16;

    public static Task WriteAsync(Stream stream, ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(tag.Length, TagBytes);
        byte[] both = new byte[TagBytes + content.Length];
        tag.CopyTo(both);
        content.CopyTo(both.AsMemory(TagBytes));
        return Frame.WriteAsync(stream, both, cancellationToken);
    }

    public static async Task<(ReadOnlyMemory<byte> Tag, ReadOnlyMemory<byte> Content)> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] both = await Frame.ReadAsync(stream, Frame.Most, cancellationToken).ConfigureAwait(false);
        return both.Length >= TagBytes
            ? (both.AsMemory(0, TagBytes), both.AsMemory(TagBytes))
            : throw new InvalidDataException("The message has no tag.");
    }
}
