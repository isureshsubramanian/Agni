namespace AgniWatch.Reader;

internal sealed record LogState(DateTimeOffset? First, DateTimeOffset? Last, long Lines, IReadOnlyList<string> Damage, IReadOnlyList<string> Gaps, bool OlderDeleted, long End)
{
    public bool Whole => Damage.Count == 0 && Gaps.Count == 0;
}

internal static class LogReading
{
    internal const string MissingBeginning = "Older log files are not here, and the log does not say that the website deleted them. If you moved them yourself, this is fine. If not, somebody removed them.";

    private const int Tries = 5;
    private const int MostTold = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(100);

    public static void CheckThere(string folder)
    {
        LogFile.CheckReadable(folder);
        if (!HasNewest(folder) && Names(folder).Length == 0)
        {
            throw new FileNotFoundException(null, LogFile.Name);
        }
    }

    public static async Task<(T Question, LogState State)> ReadAsync<T>(string folder, Func<T> start, Wording wording, DateTimeOffset now, CancellationToken cancellationToken)
        where T : ILogQuestion
    {
        CheckThere(folder);
        for (int attempt = 1; ; attempt++)
        {
            string[] before = Names(folder);
            bool newest = HasNewest(folder);
            T question = start();
            bool gone = false;
            try
            {
                if (newest || attempt == Tries)
                {
                    LogState state = new Pass(folder, wording, now, question, cancellationToken).Read(newest ? [.. before, LogFile.Name] : before, newest);
                    bool moved = !before.SequenceEqual(Names(folder)) || newest != HasNewest(folder);
                    if (!moved && (state.Damage.Count == 0 || attempt == Tries || !await GrewAsync(folder, state.End, cancellationToken).ConfigureAwait(false)))
                    {
                        return (question, state);
                    }

                    if (attempt == Tries)
                    {
                        return (question, state with { Damage = ["The website changed its log files while they were read. Please ask again."] });
                    }
                }
            }
            catch (FileNotFoundException)
            {
                gone = true;
            }

            if (gone && attempt == Tries)
            {
                throw new LogProblemException("The website changes its log files faster than they can be read. Please ask again.");
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<bool> GrewAsync(string folder, long end, CancellationToken cancellationToken)
    {
        await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        FileInfo file = new(Path.Combine(folder, LogFile.Name));
        return file.Exists && file.Length != end;
    }

    private static bool HasNewest(string folder) => File.Exists(Path.Combine(folder, LogFile.Name));

    private static string[] Names(string folder) => [.. LogArchive.List(folder).Select(static one => one.Name)];

    private sealed class Pass(string folder, Wording wording, DateTimeOffset now, ILogQuestion question, CancellationToken cancellationToken)
    {
        private readonly List<string> damage = [];
        private readonly List<string> gaps = [];
        private DateTimeOffset? first;
        private DateTimeOffset? last;
        private long lines;
        private long strange;
        private long moreGaps;
        private long early;
        private DateTimeOffset latest;
        private string deletedTo = "";

        public LogState Read(string[] names, bool newest)
        {
            string missing = "", link = "", before = "";
            long end = 0;
            foreach (string name in names)
            {
                using FileStream file = LogFile.OpenRead(Path.Combine(folder, name));
                LogChain.ScanResult found = LogChain.Scan(file, Take);
                end = file.Position;
                if (found.Refuse)
                {
                    damage.Add($"{name}: line {found.FirstBad} was changed, removed or added by hand. From there on nothing in this file is proven.");
                }
                else if (found.DamageDetail is not null)
                {
                    damage.Add($"{name}: the last line was cut off. This happens when the website or the computer stopped suddenly.");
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

            if (!newest)
            {
                damage.Add($"The newest log file, {LogFile.Name}, is gone. Everything after {before} is missing.");
            }

            bool deleted = missing.Split(' ', ',') is ["after", { Length: > 0 } older, ..] && string.CompareOrdinal(older, deletedTo) <= 0;
            if (missing.Length > 0 && !deleted)
            {
                gaps.Add(MissingBeginning);
            }

            if (strange > 0)
            {
                damage.Add($"{strange} lines have no readable time and were left out.");
            }

            if (early > 0)
            {
                gaps.Add($"{early} lines have a time in the future, up to {wording.Time(latest)}. They count as now. The clock of this computer was wrong then, or it is wrong now.");
            }

            if (lines == 0)
            {
                gaps.Add("The log is empty.");
            }

            if (moreGaps > 0)
            {
                gaps.Add($"There are {moreGaps} more gaps of this kind.");
            }

            return new LogState(first, last, lines, damage, gaps, deleted, end);
        }

        private void Take(System.Text.Json.JsonElement line, bool proven)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LogRecord.Read(line, proven) is not { } record)
            {
                strange++;
                return;
            }

            if (ComputerClock.IsAhead(record.Time, now))
            {
                early++;
                latest = record.Time > latest ? record.Time : latest;
                record = record with { Time = now };
            }

            lines++;
            first = first is null || record.Time < first ? record.Time : first;
            last = last is null || record.Time > last ? record.Time : last;
            if (proven && record.Kind == Events.LogDeleted)
            {
                string to = record.Detail[(record.Detail.LastIndexOf(' ') + 1)..];
                deletedTo = string.CompareOrdinal(to, deletedTo) > 0 ? to : deletedTo;
            }

            string gap = record.Kind.Number switch
            {
                902 => $"Before {wording.Time(record.Time)} a line was cut off by a sudden stop. The website noticed it itself.",
                903 when record.Lost > 0 => $"Before {wording.Time(record.Time)} {record.Lost} events were lost, because the log could not be written.",
                908 => $"At {wording.Time(record.Time)} the newest log file was missing or empty. Either somebody removed it and its events are lost, or the website stopped just while it changed files.",
                _ => "",
            };
            if (gap.Length > 0 && gaps.Count < MostTold)
            {
                gaps.Add(gap);
            }
            else if (gap.Length > 0)
            {
                moreGaps++;
            }

            question.Take(record);
        }
    }
}
