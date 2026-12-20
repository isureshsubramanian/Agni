namespace Agni.Diagnostics;

public sealed class FileWriteException : IOException
{
    public FileWriteException()
        : this(string.Empty, string.Empty)
    {
    }

    public FileWriteException(string message)
        : this(string.Empty, message)
    {
    }

    public FileWriteException(string message, Exception innerException)
        : base(message, innerException)
    {
        Target = string.Empty;
    }

    public FileWriteException(string target, string reason, Exception? innerException = null)
        : base(reason, innerException)
    {
        Target = target ?? string.Empty;
        ReadOnly = innerException is UnauthorizedAccessException;
    }

    public string Target { get; }

    public bool ReadOnly { get; }

    public static FileWriteException From(string target, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception as FileWriteException ?? new FileWriteException(target, Reason(exception), exception);
    }

    public static string Reason(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is UnauthorizedAccessException
            ? "agni may not write there (the folder or the file is read-only)"
            : exception.Message.ReplaceLineEndings(" ").Trim().TrimEnd('.');
    }

    public static bool IsWriteFailure(Exception exception) =>
        exception is UnauthorizedAccessException
        || (exception is IOException and not FileNotFoundException and not DirectoryNotFoundException and not PathTooLongException and not EndOfStreamException);
}
