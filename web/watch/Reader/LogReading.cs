namespace AgniWatch.Reader;

internal sealed record LogState(DateTimeOffset? First, DateTimeOffset? Last, long Lines, IReadOnlyList<string> Damage, IReadOnlyList<string> Notes);

internal static class LogReading
{
    private const int Tries = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    public static async Task<(T Question, LogState State)> ReadAsync<T>(string folder, Func<T> start, CancellationToken cancellationToken)
        where T : ILogQuestion
    {
        LogFile.CheckReadable(folder);
        for (int attempt = 1; ; attempt++)
        {
            string[] before = Names(folder);
            T question = start();
            try
            {
                (LogState state, bool moving) = Read(folder, before, question, cancellationToken);
                bool changed = !before.SequenceEqual(Names(folder));
                if (attempt == Tries || !changed && !moving)
                {
                    return (question, changed ? state with { Damage = [.. state.Damage, "The log files changed while they were read. Please ask again."] } : state);
                }
            }
            catch (FileNotFoundException) when (attempt < Tries)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string[] Names(string folder) => [.. LogArchive.List(folder).Select(static one => one.Name)];

    private static (LogState State, bool Moving) Read(string folder, string[] archives, ILogQuestion question, CancellationToken cancellationToken)
    {
        DateTimeOffset? first = null, last = null;
        long lines = 0, strange = 0;
        List<string> damage = [], notes = [];
        string deletedTo = "", missing = "", link = "", before = "";
        bool moving = false;
        foreach (string name in archives.Append(LogFile.Name))
        {
            using FileStream file = LogFile.OpenRead(Path.Combine(folder, name));
            LogChain.ScanResult found = LogChain.Scan(file, (line, proven) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (LogRecord.Read(line, proven) is not { } record)
                {
                    strange++;
                    return;
                }

                lines++;
                first = first is null || record.Time < first ? record.Time : first;
                last = last is null || record.Time > last ? record.Time : last;
                if (proven && record.Kind == Events.LogDeleted)
                {
                    string to = record.Detail[(record.Detail.LastIndexOf(' ') + 1)..];
                    deletedTo = string.CompareOrdinal(to, deletedTo) > 0 ? to : deletedTo;
                }

                question.Take(record);
            });
            if (found.Refuse)
            {
                damage.Add($"{name}: line {found.FirstBad} was changed, removed or added by hand. From there on nothing in this file is proven.");
            }
            else if (found.DamageDetail is not null)
            {
                moving |= name == LogFile.Name;
                damage.Add($"{name}: the last line was cut off. This happens when the website or the computer stopped suddenly.");
            }
            else if (found.FirstBad is { } cut)
            {
                notes.Add($"{name}: line {cut} was cut off, probably by a sudden stop. The website noticed it itself and went on.");
            }

            if (before.Length == 0)
            {
                missing = found.Link ?? "";
            }
            else if (!found.Refuse && found.Link != link)
            {
                damage.Add($"{name} does not continue {before}. A file between them was changed or removed.");
            }

            link = LogArchive.Link(name, found.Chain);
            before = name;
        }

        if (missing.Length > 0)
        {
            string older = missing.Split(' ', ',') is ["after", { } named, ..] ? named : "";
            if (older.Length > 0 && string.CompareOrdinal(older, deletedTo) <= 0)
            {
                notes.Add("Older log files were deleted as planned, because their time was over.");
            }
            else
            {
                damage.Add("Older log files are gone, and the log does not say that the website deleted them. Somebody moved or deleted them.");
            }
        }

        if (strange > 0)
        {
            damage.Add($"{strange} lines have no readable time and were left out.");
        }

        return (new LogState(first, last, lines, damage, notes), moving);
    }
}
