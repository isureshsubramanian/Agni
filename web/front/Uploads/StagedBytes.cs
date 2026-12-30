namespace AgniWeb.Front;

internal static class StagedBytes
{
    private const int WindowsFileExists = unchecked((int)0x80070050);
    private const int UnixFileExists = 17;

    internal static async Task<FileStream?> SaveAsync(
        string generatedPath,
        ReadOnlyMemory<byte> checkedContent,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(generatedPath);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        cancellationToken.ThrowIfCancellationRequested();

        if (checkedContent.Length > limit)
        {
            return null;
        }

        FileStream? opened = TryCreate(generatedPath);
        if (opened is null)
        {
            return null;
        }

        try
        {
            await opened.WriteAsync(checkedContent, cancellationToken).ConfigureAwait(false);
            await opened.FlushAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return opened;
        }
        catch
        {
            await opened.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static FileStream? TryCreate(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
            BufferSize = 0
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            return new FileStream(path, options);
        }
        catch (IOException exception) when (IsAlreadyPresent(exception))
        {
            return null;
        }
    }

    private static bool IsAlreadyPresent(IOException exception) =>
        exception.HResult == (OperatingSystem.IsWindows() ? WindowsFileExists : UnixFileExists);
}
