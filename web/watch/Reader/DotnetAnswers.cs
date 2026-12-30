using AgniWatch.Dotnet;
using AgniWatch.Live;

namespace AgniWatch.Reader;

internal sealed class DotnetAnswers(string folder, Wording wording, TimeProvider time, Func<Uri, CancellationToken, Task<string>>? fetch = null)
{
    public async Task<LogAnswer> AskAsync(CancellationToken cancellationToken)
    {
        LogFile.CheckReadable(folder);
        List<string> damage = [], gaps = [];
        string? version = await ReadVersionAsync(damage, gaps, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return damage.Count > 0
                ? Unreadable(damage)
                : new LogAnswer("The .NET version of the website is not known.", false, [],
                    ["Start the website with a current Agni.Web so it records its .NET version, or name its log folder with --log."])
                { Good = "" };
        }

        if (version.Contains('-', StringComparison.Ordinal))
        {
            return new LogAnswer("The website contains a preview of .NET.", false, [Wording.Facts("", (".NET version", Wording.Foreign(LogText.Show(version))), ("Answer", new("Not known")))],
                ["Microsoft's list says too little about previews. Use a finished version of .NET for a website that others can open."])
            { Good = "" };
        }

        if (!DotnetList.TryParseVersion(version, out Version? parsed, out string normalized) || parsed is null)
        {
            damage.Add("The .NET version in the website's files is not valid.");
            return Unreadable(damage);
        }

        DotnetCheck check = new(folder, time, fetch);
        DotnetCheckResult result = await check.CheckAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (check.CacheProblem.Length > 0)
        {
            damage.Add(check.CacheProblem);
        }

        return Format(result, parsed.Major, damage, gaps) with { Gaps = gaps };
    }

    private async Task<string?> ReadVersionAsync(List<string> damage, List<string> gaps, CancellationToken cancellationToken)
    {
        LiveFolder live = new(folder);
        LiveState? state = live.ReadState();
        if (live.Problem.Length > 0)
        {
            damage.Add(live.Problem);
        }
        else if (state?.Dotnet is { Length: > 0 } liveDotnet)
        {
            gaps.AddRange(new LiveAnswers(wording, time.GetUtcNow()).Doubts(state));
            return liveDotnet;
        }

        if (!File.Exists(Path.Combine(folder, LogFile.Name)) && LogArchive.List(folder).Count == 0)
        {
            return null;
        }

        (StartedDotnetQuestion question, LogState logState) = await LogReading.ReadAsync(folder, static () => new StartedDotnetQuestion(), wording, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        damage.AddRange(logState.Damage);
        gaps.AddRange(logState.Gaps);
        return question.DotnetVersion;
    }

    private LogAnswer Format(DotnetCheckResult result, int major, List<string> damage, List<string> gaps)
    {
        DateTimeOffset now = time.GetUtcNow();
        List<string> notes = [];
        if (result.FromCache && result.Problem.Length > 0)
        {
            notes.Add($"Last checked {Ago(result.CheckedAt, now)}. Today's list could not be read: {result.Problem}");
        }

        return result.Status switch
        {
            DotnetStatus.Safe => new LogAnswer(
                result.FromCache ? $".NET {result.Version} was safe as far as known." : $".NET {result.Version} is safe as far as known.",
                true,
                [Wording.Facts("",
                    (".NET version", Wording.Foreign(LogText.Show(result.Version))),
                    ("Answer", new(damage.Count + gaps.Count > 0 ? "Not known" : "Safe as far as known")),
                    ("Checked", new(CheckedText(result, now))),
                    ("Newest seen", new(NewestText(result))))],
                notes)
            { Damage = damage, Good = "", NotKnown = $"The website may contain .NET {result.Version}, but this is not certain. Whether its .NET is safe is not known." },

            DotnetStatus.UpdateNeeded => new LogAnswer(
                result.Unsupported && result.Cves.Count == 0 ? $".NET {result.Version} gets no security updates any more. Update needed."
                    : $".NET {result.Version} has known security problems. Update needed.",
                true,
                [Wording.Facts("",
                    (".NET version", Wording.Foreign(LogText.Show(result.Version))),
                    ("Answer", new("Update needed")),
                    ("Newer version", Wording.Foreign(LogText.Show(result.NewerVersion ?? ""))),
                    ("Release date", new(result.NewerDate is { } date ? $"{date:yyyy-MM-dd}" : "")),
                    ("Problems", Wording.Foreign(LogText.Show(result.Cves.Count > 0 ? string.Join(", ", result.Cves) : result.Unsupported ? "this version is no longer supported" : "listed as a security update"))),
                    ("Checked", new(CheckedText(result, now))),
                    ("What to do", new(result.Unsupported && result.NewerVersion == result.Version ? "Move the website to a newer main version of .NET: https://dotnet.microsoft.com/download" : $"Install the new .NET {major} SDK from https://dotnet.microsoft.com/download, run agniweb build again, and copy the files again.")))],
                notes)
            { Damage = damage, Good = "" },

            _ => new LogAnswer(
                $".NET {result.Version}: whether there are security problems is not known.",
                false,
                [Wording.Facts("",
                    (".NET version", Wording.Foreign(LogText.Show(result.Version))),
                    ("Answer", new("Not known")))],
                [.. notes, result.Problem, "Run agniwatch dotnet again when Microsoft's list can be reached."])
            { Damage = damage, Good = "" },
        };
    }

    private string CheckedText(DotnetCheckResult result, DateTimeOffset now) =>
        result.FromCache
            ? $"{wording.Time(result.CheckedAt)} (last checked {Ago(result.CheckedAt, now)})"
            : wording.Time(result.CheckedAt);

    private static string NewestText(DotnetCheckResult result) =>
        result.NewerVersion is not { Length: > 0 } newer
            ? ""
            : result.NewerDate is { } date
                ? $"{LogText.Show(newer)} ({date:yyyy-MM-dd})"
                : LogText.Show(newer);

    private static string Ago(DateTimeOffset checkedAt, DateTimeOffset now)
    {
        int days = Math.Max(0, (int)Math.Floor((now - checkedAt).TotalDays));
        return days switch
        {
            0 => "today",
            1 => "1 day ago",
            _ => $"{days} days ago",
        };
    }

    private static LogAnswer Unreadable(IReadOnlyList<string> damage) =>
        new("The .NET version of the website could not be read.", false, [], []) { Damage = damage, Good = "" };

    private sealed class StartedDotnetQuestion : ILogQuestion
    {
        public string? DotnetVersion { get; private set; }

        public void Take(LogRecord record)
        {
            if (record.Kind != Events.Started)
            {
                return;
            }

            int at = record.Detail.IndexOf(".NET ", StringComparison.Ordinal);
            if (at < 0)
            {
                return;
            }

            string tail = record.Detail[(at + 5)..];
            int end = tail.IndexOfAny([' ', ',', ';']);
            string candidate = end < 0 ? tail : tail[..end];
            if (candidate.Length > 0)
            {
                DotnetVersion = candidate;
            }
        }

        public LogAnswer Tell(LogState state) => new("", false, [], []);
    }
}
