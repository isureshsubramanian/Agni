using System.Globalization;

namespace AgniWatch.Dotnet;

public enum DotnetStatus
{
    Unknown,
    Safe,
    UpdateNeeded,
}

public sealed record DotnetCheckResult(
    DotnetStatus Status,
    string Version,
    DateTimeOffset CheckedAt,
    string? NewerVersion,
    DateOnly? NewerDate,
    IReadOnlyList<string> Cves,
    bool FromCache,
    bool CheckDue,
    string Problem)
{
    public bool Unsupported { get; init; }
}

public sealed class DotnetCheck
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);
    public static readonly TimeSpan MaxCacheAge = TimeSpan.FromDays(30);

    private readonly DotnetCache? cache;
    private readonly TimeProvider time;
    private readonly Func<Uri, CancellationToken, Task<string>> fetch;

    public DotnetCheck(string? logFolder = null, TimeProvider? time = null) : this(logFolder, time, null)
    {
    }

    internal DotnetCheck(string? logFolder, TimeProvider? time, Func<Uri, CancellationToken, Task<string>>? fetch)
    {
        cache = logFolder is null ? null : new DotnetCache(logFolder);
        this.time = time ?? TimeProvider.System;
        this.fetch = fetch ?? DotnetFeed.DownloadAsync;
    }

    public static string VersionInside
    {
        get
        {
            string description = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
            return description[(description.LastIndexOf(' ') + 1)..];
        }
    }

    public string CacheProblem { get; private set; } = "";

    public static Uri FeedUri(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return new Uri(string.Create(CultureInfo.InvariantCulture, $"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{version.Major}.{version.Minor}/releases.json"));
    }

    public DotnetCheckResult? Last(string version)
    {
        if (cache is null)
        {
            CacheProblem = "";
            return null;
        }

        DotnetCheckResult? found = cache.Read(version, time.GetUtcNow());
        CacheProblem = cache.Problem;
        return found;
    }

    public async Task<DotnetCheckResult> CheckDailyAsync(string version, CancellationToken cancellationToken)
    {
        DotnetCheckResult? cached = Last(version);
        if (cached is { CheckDue: false })
        {
            return cached;
        }

        return await CheckAsync(version, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DotnetCheckResult> CheckAsync(string version, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        if (!DotnetList.TryParseVersion(version, out Version? parsed, out string normalized) || parsed is null)
        {
            return new DotnetCheckResult(DotnetStatus.Unknown, version, now, null, null, [], FromCache: false, CheckDue: true, version.Contains('-', StringComparison.Ordinal) ? "This is a preview of .NET. Microsoft's list says too little about previews." : "The .NET version is not valid.");
        }

        string problem;
        try
        {
            string json = await fetch(FeedUri(parsed), cancellationToken).ConfigureAwait(false);
            DotnetCheckResult fresh = DotnetList.Judge(json, normalized, now);
            if (fresh.Status != DotnetStatus.Unknown)
            {
                if (cache is not null)
                {
                    cache.Write(fresh);
                    CacheProblem = cache.Problem;
                }

                return fresh;
            }

            problem = fresh.Problem;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException error) when (error is not LogProblemException)
        {
            problem = error.Message;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            problem = "Microsoft's list could not be read.";
        }

        if (Last(normalized) is { } saved)
        {
            return saved with { FromCache = true, CheckDue = true, Problem = problem };
        }

        return new DotnetCheckResult(DotnetStatus.Unknown, normalized, now, null, null, [], FromCache: false, CheckDue: true, problem);
    }
}
