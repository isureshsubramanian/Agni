namespace Agni.Web;

internal sealed class UnfinishedFile : IAsyncDisposable
{
    private const FileShare Sharing = FileShare.ReadWrite | FileShare.Delete;

    internal UnfinishedFile(string path)
    {
        Path = path;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.Read | FileShare.Delete,
            BufferSize = 16384,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        Content = new FileStream(path, options);
    }

    internal string Path { get; }

    internal FileStream Content { get; }

    internal FileStream OpenReadOnly() =>
        new(Path, FileMode.Open, FileAccess.Read, Sharing, 16384, FileOptions.Asynchronous);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Content.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            File.Delete(Path);
        }
    }
}
