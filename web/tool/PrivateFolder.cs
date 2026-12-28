namespace AgniWeb.Tool;

internal sealed class PrivateFolder : IAsyncDisposable
{
    public const string Start = "agniweb-build-";

    private static readonly TimeSpan Forgotten = TimeSpan.FromDays(1);

    public PrivateFolder()
    {
        RemoveForgotten();
        Place = Directory.CreateTempSubdirectory(Start).FullName;
    }

    public string Place { get; }

    public async ValueTask DisposeAsync()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(Place, recursive: true);
                return;
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                if (attempt == 40)
                {
                    await Console.Error.WriteLineAsync($"The temporary folder {Place} could not be removed. Please delete it.").ConfigureAwait(false);
                    return;
                }

                await Task.Delay(50).ConfigureAwait(false);
            }
        }
    }

    private static void RemoveForgotten()
    {
        foreach (DirectoryInfo old in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(Start + "*"))
        {
            try
            {
                if (old.LastWriteTimeUtc < DateTime.UtcNow - Forgotten)
                {
                    old.Delete(recursive: true);
                }
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                continue;
            }
        }
    }
}
