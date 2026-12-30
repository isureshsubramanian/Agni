namespace AgniWeb.Front;

internal static class CompleteBody
{
    internal static async Task<byte[]?> ReadAsync(
        Stream content,
        long? declaredLength,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();

        if (declaredLength is long declared && (declared < 0 || declared > maximumBytes))
        {
            return null;
        }

        using MemoryStream buffer = new();
        FileReceiveResult received = await FileReceiver.ReceiveAsync(content, buffer, maximumBytes, declaredLength, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return received.IsCompleted ? buffer.ToArray() : null;
    }
}
