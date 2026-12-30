using System.Collections.Frozen;

namespace AgniWeb.Front;

internal enum FileDownloadDecision
{
    Denied = 0,
    Allowed = 1
}

internal readonly record struct FileDownloadAuthorization(string? FileId, FileDownloadDecision Decision);

internal static class FileDownload
{

    private static readonly FrozenDictionary<string, string> AttachmentHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Cache-Control"] = "private, no-store",
            ["Content-Disposition"] = "attachment; filename=\"download\"",
            ["Content-Security-Policy"] = "default-src 'none'; sandbox",
            ["Content-Type"] = "application/octet-stream",
            ["X-Content-Type-Options"] = "nosniff"
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static FrozenDictionary<string, string>? GetHeaders(
        string? requestedFileId,
        FileDownloadAuthorization authorization)
    {
        var allowed = IsValidFileId(requestedFileId)
            && authorization.Decision == FileDownloadDecision.Allowed
            && string.Equals(requestedFileId, authorization.FileId, StringComparison.Ordinal);

        return allowed ? AttachmentHeaders : null;
    }

    private static bool IsValidFileId(string? fileId) =>
        !string.IsNullOrWhiteSpace(fileId)
        && !fileId.Any(char.IsControl);
}
