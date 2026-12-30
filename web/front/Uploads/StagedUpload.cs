using System.Collections.Frozen;

namespace AgniWeb.Front;

internal sealed class StagedUpload : IAsyncDisposable
{
    private readonly PrivateFolder folder;
    private readonly FileStream file;

    private StagedUpload(PrivateFolder folder, FileStream file, string name, int length, long release)
    {
        this.folder = folder;
        this.file = file;
        Name = name;
        Length = length;
        BytesToRelease = release;
    }

    internal string Name { get; }
    internal int Length { get; }
    internal long BytesToRelease { get; }

    internal static async Task<StagedUpload?> PrepareAsync(Stream source, long? declaredLength,
        ReservedBytes reservation, int byteLimit, long pixelLimit, FileKind allowed, FileClearance clearance,
        string webRoot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clearance);
        cancellationToken.ThrowIfCancellationRequested();
        if (allowed == FileKind.Unknown || reservation.ReleaseAfter(0) is null || byteLimit < 0)
        {
            return null;
        }

        int limit = (int)Math.Min(byteLimit, reservation.Reserved);
        byte[]? body = await CompleteBody.ReadAsync(source, declaredLength, limit, cancellationToken).ConfigureAwait(false);
        if (body is not { Length: > 0 })
        {
            return null;
        }

        using MemoryStream original = new(body, writable: false);
        KindResult detected = await FileKinds.ReadAsync(original, limit, cancellationToken).ConfigureAwait(false);
        if (detected.Kind != allowed)
        {
            return null;
        }

        byte[]? final = allowed switch
        {
            FileKind.Png => PngPrivacy.Clean(body, pixelLimit, cancellationToken),
            FileKind.Gif => GifPrivacy.Clean(body, pixelLimit, cancellationToken),
            FileKind.Jpeg => JpegPrivacy.Clean(body, pixelLimit, cancellationToken),
            FileKind.Webp => WebpPrivacy.Clean(body, pixelLimit, cancellationToken),
            FileKind.Pdf or FileKind.Text => body,
            _ => null
        };

        if (final is null || reservation.ReleaseAfter(final.Length) is not long release)
        {
            return null;
        }

        if (!ReferenceEquals(final, body))
        {
            using MemoryStream cleaned = new(final, writable: false);
            KindResult check = await FileKinds.ReadAsync(cleaned, limit, cancellationToken).ConfigureAwait(false);
            if (check.Kind != allowed)
            {
                return null;
            }
        }

        using SnapshotStream snapshot = new(final);
        if (await clearance.EvaluateAsync(snapshot, cancellationToken).ConfigureAwait(false) != ClearanceDecision.Released
            || !snapshot.Consumed)
        {
            return null;
        }

        PrivateFolder place = PrivateFolder.Create("agni-upload-");
        FileStream? opened = null;
        try
        {
            string name = StoredName.Create();
            if (StoredName.Place(place.Place, webRoot, name) is not { } path)
            {
                return null;
            }

            opened = await StagedBytes.SaveAsync(path, final, limit, cancellationToken).ConfigureAwait(false);
            return opened is null ? null : new(place, opened, name, final.Length, release);
        }
        finally
        {
            if (opened is null)
            {
                place.Dispose();
            }
        }
    }

    internal async Task<Attachment?> DownloadAsync(FileDownloadAuthorization authorization, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FileDownload.GetHeaders(Name, authorization) is not { } headers)
        {
            return null;
        }

        byte[] bytes = new byte[Length];
        int offset = 0;
        while (offset < bytes.Length)
        {
            int read = await RandomAccess.ReadAsync(file.SafeFileHandle, bytes.AsMemory(offset), offset, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            offset += read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(headers, bytes);
    }

    internal sealed record Attachment(FrozenDictionary<string, string> Headers, byte[] Content);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await file.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            folder.Dispose();
        }
    }
}
