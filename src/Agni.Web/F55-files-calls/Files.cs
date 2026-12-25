using Microsoft.AspNetCore.Http;

namespace Agni.Web;

public sealed class Files
{
    private readonly StoreFolder folder;
    private readonly UploadScanner? scanner;

    public Files(string root, long maxUploadBytes = 10_000_000, UploadScanner? scanner = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUploadBytes);
        MaxUploadBytes = maxUploadBytes;
        this.scanner = scanner;
        folder = new StoreFolder(root);
    }

    public long MaxUploadBytes { get; }

    public FileStream? Open(string name) => folder.Open(name);

    public void Remove(string name) => folder.Remove(name);

    public IResult Download(string name, string? displayName = null) =>
        new FileResponse(() => Open(name), name, string.IsNullOrEmpty(displayName) ? name : displayName);

    public Task<StoredUpload> KeepAsync(Stream upload, string displayName, CancellationToken cancellationToken) =>
        KeepAsync(upload, displayName, MaxUploadBytes, null, cancellationToken);

    public async Task<StoredUpload> KeepAsync(Stream upload, string displayName, long maxUploadBytes, long? announcedBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxUploadBytes);
        cancellationToken.ThrowIfCancellationRequested();
        if (announcedBytes > maxUploadBytes)
        {
            throw TooLarge();
        }

        await using UnfinishedFile raw = folder.CreateUnfinished();
        await ReceiveAsync(upload, raw.Content, maxUploadBytes, cancellationToken).ConfigureAwait(false);
        if (scanner is not null)
        {
            await using FileStream scan = raw.OpenReadOnly();
            Task<bool> scanning = Task.Run(() => scanner(scan, cancellationToken).AsTask(), cancellationToken);
            if (!await scanning.WaitAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new UploadRefusedException(UploadFailure.RefusedByScanner);
            }
        }

        raw.Content.Position = 0;
        await using UnfinishedFile clean = folder.CreateUnfinished();
        string extension = await ImageUpload.RewriteAsync(raw.Content, clean.Content, cancellationToken).ConfigureAwait(false);
        await clean.Content.FlushAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        string name = folder.Publish(clean, extension);
        return new StoredUpload(name, displayName, FileResponse.ContentType(name));
    }

    private static async Task ReceiveAsync(Stream upload, FileStream target, long limit, CancellationToken token)
    {
        byte[] buffer = new byte[16384];
        long left = limit;
        while (true)
        {
            int wanted = (int)Math.Min(buffer.Length - 1, left) + 1;
            int count = await upload.ReadAsync(buffer.AsMemory(0, wanted), token).ConfigureAwait(false);
            if (count == 0)
            {
                break;
            }

            if (count > left)
            {
                throw TooLarge();
            }

            await target.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            left -= count;
        }

        await target.FlushAsync(token).ConfigureAwait(false);
    }

    private static UploadRefusedException TooLarge() => new(UploadFailure.TooLarge);
}
