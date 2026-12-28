using System.Globalization;

namespace AgniWatch.Reader;

public sealed class LogReader
{
    internal const string QuestionFolder = "questions";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);
    private readonly string folder;
    private readonly string version;
    private readonly TimeProvider time;
    private readonly Wording wording;

    public LogReader(string folder, string version, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(time);
        this.folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        this.version = version;
        this.time = time;
        wording = new Wording(time.LocalTimeZone);
    }

    public Task<LogAnswer> RequestAsync(string number, CancellationToken cancellationToken) =>
        AskAsync(() => new NumberQuestion(number, wording), cancellationToken);

    public async Task<LogAnswer> PersonAsync(string who, string person, int days, CancellationToken cancellationToken)
    {
        await WriteDownAsync(who, $"person: {person}, last {days} days", cancellationToken).ConfigureAwait(false);
        return await AskAsync(() => new PersonQuestion(LogText.Clean(person), Since(days), days, wording), cancellationToken).ConfigureAwait(false);
    }

    public Task<LogAnswer> RefusedAsync(int days, CancellationToken cancellationToken) =>
        AskAsync(() => new RefusedQuestion(Since(days), days, wording), cancellationToken);

    public Task<LogAnswer> CompareAsync(string? older, string? newer, CancellationToken cancellationToken) =>
        AskAsync(() => new CompareQuestion(older, newer, wording), cancellationToken);

    public Task<LogAnswer> CheckAsync(CancellationToken cancellationToken) =>
        AskAsync(() => new CheckQuestion(wording), cancellationToken);

    public async Task<LogAnswer> IncidentAsync(string who, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        await WriteDownAsync(who, string.Create(CultureInfo.InvariantCulture, $"incident: {from.UtcDateTime:s}Z to {to.UtcDateTime:s}Z"), cancellationToken).ConfigureAwait(false);
        return await AskAsync(() => new IncidentQuestion(from, to, wording), cancellationToken).ConfigureAwait(false);
    }

    public Task<LogAnswer> MonthAsync(DateOnly month, CancellationToken cancellationToken) =>
        AskAsync(() => new MonthQuestion(month, time.GetUtcNow(), wording), cancellationToken);

    private DateTimeOffset Since(int days) => time.GetUtcNow().AddDays(-days);

    private async Task<LogAnswer> AskAsync<T>(Func<T> start, CancellationToken cancellationToken) where T : ILogQuestion
    {
        (T question, LogState state) = await LogReading.ReadAsync(folder, start, cancellationToken).ConfigureAwait(false);
        TimeSpan offset = time.LocalTimeZone.GetUtcOffset(time.GetUtcNow());
        return question.Tell(state) with
        {
            Damage = state.Damage,
            Zone = "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString("hh\\:mm", CultureInfo.InvariantCulture),
        };
    }

    private async Task WriteDownAsync(string who, string question, CancellationToken cancellationToken)
    {
        LogFile.CheckReadable(folder);
        LogFile.OpenRead(Path.Combine(folder, LogFile.Name)).Dispose();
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
