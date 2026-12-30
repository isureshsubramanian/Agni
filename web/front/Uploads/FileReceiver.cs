namespace AgniWeb.Front;

internal enum FileReceiveStatus
{
    Incomplete = 0,
    Completed = 1,
    LimitExceeded = 2,
}

internal readonly record struct FileReceiveResult(FileReceiveStatus Status, long BytesWritten)
{
    public bool IsCompleted => Status == FileReceiveStatus.Completed;
}

internal static class FileReceiver
{
    private const int MaximumBufferSize = 81920;

    public static async Task<FileReceiveResult> ReceiveAsync(
        Stream source,
        Stream destination,
        long maximumBytes,
        long? expectedBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);

        if (expectedBytes is long expected)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(expected, nameof(expectedBytes));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(expected, maximumBytes, nameof(expectedBytes));
        }

        if (!source.CanRead)
        {
            throw new ArgumentException("The source stream must be readable.", nameof(source));
        }

        if (!destination.CanWrite)
        {
            throw new ArgumentException("The destination stream must be writable.", nameof(destination));
        }

        if (ReferenceEquals(source, destination))
        {
            throw new ArgumentException("The source and destination must be different streams.", nameof(destination));
        }

        long limit = expectedBytes ?? maximumBytes;
        byte[] buffer = new byte[(int)Math.Clamp(limit, 1L, MaximumBufferSize)];
        long written = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long remaining = limit - written;
            int requested = (int)Math.Clamp(remaining, 1L, buffer.Length);
            int read = await source
                .ReadAsync(buffer.AsMemory(0, requested), cancellationToken)
                .ConfigureAwait(false);

            if (read == 0)
            {
                FileReceiveStatus status = expectedBytes is long required && written < required
                    ? FileReceiveStatus.Incomplete
                    : FileReceiveStatus.Completed;

                return new FileReceiveResult(status, written);
            }

            if (read > remaining)
            {
                return new FileReceiveResult(FileReceiveStatus.LimitExceeded, written);
            }

            await destination
                .WriteAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);

            written += read;
        }
    }
}
