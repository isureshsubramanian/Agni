namespace AgniWeb.Front;

internal enum ScanVerdict
{
    Unknown = 0,
    Pending,
    Unavailable,
    Rejected,
    Clean
}

internal enum ClearanceDecision
{
    Withheld = 0,
    Pending,
    Unavailable,
    Failed,
    Released
}

internal delegate ValueTask<ScanVerdict> FileScanner(Stream content, CancellationToken cancellationToken);

internal sealed class FileClearance
{
    private readonly FileScanner _scanner;

    public FileClearance(FileScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        _scanner = scanner;
    }

    public async Task<ClearanceDecision> EvaluateAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (!content.CanRead || content.CanWrite)
        {
            throw new ArgumentException("The stream must be readable and not writable.", nameof(content));
        }

        cancellationToken.ThrowIfCancellationRequested();

        ScanVerdict verdict;
        try
        {
            verdict = await _scanner(content, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ClearanceDecision.Failed;
        }

        cancellationToken.ThrowIfCancellationRequested();

        return verdict switch
        {
            ScanVerdict.Clean => ClearanceDecision.Released,
            ScanVerdict.Pending => ClearanceDecision.Pending,
            ScanVerdict.Unavailable => ClearanceDecision.Unavailable,
            _ => ClearanceDecision.Withheld
        };
    }
}
