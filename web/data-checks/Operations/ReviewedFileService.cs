using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public enum FileAction { Upload, Read, Remove }

internal sealed record FileRules(string Upload, string Read, string Remove, string Kind, int MaximumBytes, long MaximumPixels);

public sealed record FileQuestion(Guid Application, FileAction Action, string Rule, long Person, string? FileId)
{
    public override string ToString() => nameof(FileQuestion);
}

public delegate Task<long?> AuthorizedOwnerAsync(FileQuestion question, CancellationToken cancellationToken);
public delegate ValueTask<bool> ScanFileAsync(Stream content, CancellationToken cancellationToken);

public sealed record CheckedAttachment(IReadOnlyDictionary<string, string> Headers, ReadOnlyMemory<byte> Content)
{
    public override string ToString() => nameof(CheckedAttachment);
}

public sealed class ReviewedFileService
{
    private readonly ReviewedOperations operations;
    private readonly FileRules rules;
    private readonly FileKind kind;
    private readonly string webRoot;
    private readonly IPrivateObjects objects;
    private readonly FileClearance clearance;
    private readonly AuthorizedOwnerAsync authorize;

    private ReviewedFileService(ReviewedOperations operations, FileRules rules, FileKind kind, string webRoot,
        IPrivateObjects objects, ScanFileAsync scan, AuthorizedOwnerAsync authorize)
    {
        this.operations = operations;
        this.rules = rules;
        this.kind = kind;
        this.webRoot = webRoot;
        this.objects = objects;
        this.authorize = authorize;
        clearance = new(async (stream, token) =>
            await scan(stream, token).ConfigureAwait(false) ? ScanVerdict.Clean : ScanVerdict.Rejected);
    }

    internal static ReviewedFileService? Open(ReviewedOperations operations, FileRules approved, string webRoot,
        IPrivateObjects objects, ScanFileAsync scan, AuthorizedOwnerAsync authorize)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(authorize);
        if (string.IsNullOrWhiteSpace(webRoot) || !Path.IsPathFullyQualified(webRoot)
            || !SiteCheck.IsFieldName(approved.Upload) || !SiteCheck.IsFieldName(approved.Read) || !SiteCheck.IsFieldName(approved.Remove)
            || approved.MaximumBytes is <= 0 or > Frame.Most || approved.MaximumPixels <= 0
            || !Enum.TryParse(approved.Kind, out FileKind kind) || !Enum.IsDefined(kind)
            || kind == FileKind.Unknown || kind.ToString() != approved.Kind)
        {
            return null;
        }

        return new(operations, approved, kind, webRoot, objects, scan, authorize);
    }

    public async Task<string?> UploadAsync(long verifiedPerson, Stream source, long? length, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var question = new FileQuestion(operations.Application, FileAction.Upload, rules.Upload, verifiedPerson, null);
        async Task<bool> AllowedAsync(CancellationToken token) =>
            operations.History.CanWrite && await authorize(question, token).ConfigureAwait(false) == verifiedPerson
                && operations.History.CanWrite;

        int limit = rules.MaximumBytes;
        if (verifiedPerson <= 0 || !source.CanRead || length is <= 0 || length > limit
            || !await AllowedAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        await using var staged = await StagedUpload.PrepareAsync(source, length, new(limit, 0, limit),
            limit, rules.MaximumPixels, kind, clearance, webRoot, cancellationToken).ConfigureAwait(false);
        return staged is not null && await operations.Store.StoreAsync(verifiedPerson, staged, objects, AllowedAsync, cancellationToken)
            .ConfigureAwait(false) ? staged.Name : null;
    }

    public async Task<CheckedAttachment?> ReadAsync(long verifiedPerson, string fileId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var question = new FileQuestion(operations.Application, FileAction.Read, rules.Read, verifiedPerson, fileId);
        if (verifiedPerson <= 0 || !StoredName.Valid(fileId)
            || await authorize(question, cancellationToken).ConfigureAwait(false) is not long owner || owner <= 0)
        {
            return null;
        }

        async Task<FileDownloadAuthorization> AccessAsync(CancellationToken token) =>
            await authorize(question, token).ConfigureAwait(false) == owner
                ? new(fileId, FileDownloadDecision.Allowed) : default;

        var file = await operations.Store.FetchAsync(verifiedPerson, owner, fileId, rules.MaximumBytes,
            objects, AccessAsync, cancellationToken).ConfigureAwait(false);
        return file is null ? null : new(file.Headers, file.Content);
    }

    public async Task<bool> RemoveAsync(long verifiedPerson, string fileId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var question = new FileQuestion(operations.Application, FileAction.Remove, rules.Remove, verifiedPerson, fileId);
        if (verifiedPerson <= 0 || !StoredName.Valid(fileId) || !operations.History.CanWrite
            || await authorize(question, cancellationToken).ConfigureAwait(false) is not long owner || owner <= 0)
        {
            return false;
        }

        async Task<bool> AllowedAsync(CancellationToken token) =>
            operations.History.CanWrite && await authorize(question, token).ConfigureAwait(false) == owner
                && operations.History.CanWrite;

        return await operations.Store.RemoveAsync(verifiedPerson, owner, fileId, objects,
            AllowedAsync, false, cancellationToken).ConfigureAwait(false);
    }
}
