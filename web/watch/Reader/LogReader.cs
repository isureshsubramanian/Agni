using System.Globalization;
using AgniWatch.Live;

namespace AgniWatch.Reader;

public sealed class LogReader
{
    internal const string QuestionFolder = "questions";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);
    private readonly string folder;
    private readonly string version;
    private readonly TimeProvider time;
    private readonly Wording wording;

    public LogReader(string folder, string version, TimeProvider time, bool worldTime)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(time);
        this.folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        this.version = version;
        this.time = time;
        wording = new Wording(time.LocalTimeZone, worldTime);
    }

    internal Func<Uri, CancellationToken, Task<string>>? Fetch { get; init; }

    public async Task<LogAnswer> RequestAsync(string who, string number, CancellationToken cancellationToken)
    {
        LogAnswer answer = await AskAboutPeopleAsync(who, $"number: {number}", () => new NumberQuestion(number, wording), cancellationToken).ConfigureAwait(false);
        LiveFolder live = new(folder);
        LiveTrace? trace = live.ReadTraces().LastOrDefault(one => one.Request == number);
        return live.Problem.Length > 0 ? answer with { Notes = [.. answer.Notes, "Where the time went is not known: " + live.Problem] }
            : answer.Found && trace is not null ? answer with { Parts = [.. answer.Parts, LiveAnswers.Trace(trace)] }
            : answer;
    }

    public LogAnswer Now()
    {
        LogFile.CheckReadable(folder);
        return new LiveAnswers(wording, time.GetUtcNow()).Now(new LiveFolder(folder));
    }

    public LogAnswer Parts()
    {
        LogFile.CheckReadable(folder);
        return new LiveAnswers(wording, time.GetUtcNow()).Parts(new LiveFolder(folder));
    }

    public LogAnswer Slow()
    {
        LogFile.CheckReadable(folder);
        return new LiveAnswers(wording, time.GetUtcNow()).Slow(new LiveFolder(folder));
    }

    public Task<LogAnswer> DotnetAsync(CancellationToken cancellationToken) => DotnetAsync(Fetch, cancellationToken);

    internal Task<LogAnswer> DotnetAsync(Func<Uri, CancellationToken, Task<string>>? fetch, CancellationToken cancellationToken) =>
        new DotnetAnswers(folder, wording, time, fetch).AskAsync(cancellationToken);

    public Task<LogAnswer> PersonAsync(string who, string person, int days, CancellationToken cancellationToken) =>
        AskAboutPeopleAsync(who, $"person: {person}, last {days} days", () => new PersonQuestion(LogText.Clean(person), Since(days), days, wording), cancellationToken);

    public Task<LogAnswer> RefusedAsync(string who, int days, CancellationToken cancellationToken) =>
        AskAboutPeopleAsync(who, $"refused: last {days} days", () => new RefusedQuestion(Since(days), days, wording), cancellationToken);

    public Task<LogAnswer> IncidentAsync(string who, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
        AskAboutPeopleAsync(who, string.Create(CultureInfo.InvariantCulture, $"incident: {from.UtcDateTime:s}Z to {to.UtcDateTime:s}Z"), () => new IncidentQuestion(from, to, wording), cancellationToken);

    public Task<LogAnswer> CompareAsync(string? older, string? newer, CancellationToken cancellationToken) =>
        AskAsync(folder, () => new CompareQuestion(older, newer, wording), cancellationToken);

    public Task<LogAnswer> MonthAsync(DateOnly month, CancellationToken cancellationToken) =>
        AskAsync(folder, () => new MonthQuestion(month, time.GetUtcNow(), wording), cancellationToken);

    public async Task<LogAnswer> CheckAsync(CancellationToken cancellationToken)
    {
        LogAnswer log = await AskAsync(folder, () => new CheckQuestion(wording), cancellationToken).ConfigureAwait(false);
        string asked = Path.Combine(folder, QuestionFolder);
        if (!Directory.Exists(asked))
        {
            return log;
        }

        IReadOnlyList<string> damage, gaps;
        try
        {
            LogAnswer questions = await AskAsync(asked, () => new CheckQuestion(wording), cancellationToken).ConfigureAwait(false);
            damage = [.. log.Damage, .. questions.Damage.Select(static one => $"{QuestionFolder}/{one}")];
            gaps = [.. log.Gaps, .. questions.Gaps.Select(static one => $"In the list of questions: {one}")];
        }
        catch (FileNotFoundException)
        {
            damage = [.. log.Damage, $"The list of questions, {QuestionFolder}/{LogFile.Name}, is gone."];
            gaps = log.Gaps;
        }

        return log with { Title = CheckQuestion.TitleOf(log.Found, damage, gaps), Damage = damage, Gaps = gaps };
    }

    private DateTimeOffset Since(int days) => time.GetUtcNow().AddDays(-days);

    private async Task<LogAnswer> AskAboutPeopleAsync<T>(string who, string question, Func<T> start, CancellationToken cancellationToken) where T : ILogQuestion
    {
        LogReading.CheckThere(folder);
        await WriteDownAsync(who, question, cancellationToken).ConfigureAwait(false);
        return await AskAsync(folder, start, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LogAnswer> AskAsync<T>(string place, Func<T> start, CancellationToken cancellationToken) where T : ILogQuestion
    {
        (T question, LogState state) = await LogReading.ReadAsync(place, start, wording, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return question.Tell(state) with { Damage = state.Damage, Gaps = state.Gaps };
    }

    private async Task WriteDownAsync(string who, string question, CancellationToken cancellationToken)
    {
        long begin = time.GetTimestamp();
        while (true)
        {
            FileEventLog log = new(Path.Combine(folder, QuestionFolder), version, time, null, static _ => { });
            await using (log.ConfigureAwait(false))
            {
                if (log.CanWrite)
                {
                    log.Write(new Happening(Events.QuestionAsked) { Who = who, Detail = question });
                    await log.DisposeAsync().ConfigureAwait(false);
                    if (log.AllWritten)
                    {
                        return;
                    }
                }
            }

            if (time.GetElapsedTime(begin) >= LongestWait)
            {
                throw new LogProblemException($"A question about people is only answered when it can be written down first, and that failed. {log.Problem}");
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }
}
