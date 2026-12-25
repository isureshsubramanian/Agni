using System.Security.Cryptography;

namespace Agni.Web;

internal sealed class UploadRemover(IRequestLog log, TimeProvider clock) : IDisposable
{
    public static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan OldAfter = TimeSpan.FromHours(24);

    private const string Prefix = "up-";

    private const int NumberBytes = 12;

    private readonly Lock _gate = new();
    private readonly List<string> _kept = [];
    private ITimer? _timer;
    private bool _closed;

    public static string NewPath(string folder) => Path.Combine(folder, Prefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(NumberBytes)));

    public void RemoveOld(string folder, CancellationToken cancellationToken)
    {
        DateTime oldest = (clock.GetUtcNow() - OldAfter).UtcDateTime;
        try
        {
            foreach (string path in Directory.EnumerateFiles(folder, Prefix + "*"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsUploadName(Path.GetFileName(path)) && File.GetLastWriteTimeUtc(path) < oldest && TryDelete(path) is { } problem)
                {
                    Tell(string.Empty, "left by an earlier run: " + problem);
                }
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Tell(string.Empty, "the upload folder could not be checked: " + problem.Message);
        }
    }

    public void Remove(string path, string requestNumber)
    {
        string? problem = TryDelete(path);
        if (problem is null)
        {
            return;
        }

        lock (_gate)
        {
            _kept.Add(path);
            TryLater();
        }

        Tell(requestNumber, problem);
    }

    public void Dispose()
    {
        string[] kept;
        lock (_gate)
        {
            _closed = true;
            _timer?.Dispose();
            _timer = null;
            kept = [.. _kept];
            _kept.Clear();
        }

        foreach (string path in kept)
        {
            if (TryDelete(path) is { } problem)
            {
                Tell(string.Empty, "still kept at the end: " + problem);
            }
        }
    }

    private static bool IsUploadName(string name) =>
        name.Length == Prefix.Length + (2 * NumberBytes) && name.StartsWith(Prefix, StringComparison.Ordinal)
        && name.Skip(Prefix.Length).All(char.IsAsciiHexDigitUpper);

    private static string? TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return problem.Message;
        }
    }

    private void TryLater()
    {
        if (!_closed)
        {
            _timer ??= clock.CreateTimer(_ => TryAgain(), null, TryAgainAfter, Timeout.InfiniteTimeSpan);
        }
    }

    private void TryAgain()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _kept.RemoveAll(static path => TryDelete(path) is null);
            if (_kept.Count > 0)
            {
                TryLater();
            }
        }
    }

    private void Tell(string requestNumber, string problem) =>
        log.Write(new RequestLogLine(clock.GetUtcNow(), "server", null, 0, 0, requestNumber, null, "upload-kept", problem));
}
