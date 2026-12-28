using System.Globalization;
using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmTail(string folder, TimeProvider time, string active = LogFile.Name)
{
    private const int MostFormer = 10;
    private static readonly TimeSpan CheckAgain = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, Part> parts = new(StringComparer.Ordinal);
    private readonly Queue<Part> former = [];
    private bool read;
    private bool sawActive;
    private string deletedThrough = "";
    private long checkedAt;

    public string Problem { get; private set; } = "";
    public string Gap { get; private set; } = "";

    public TailResult Read(Func<JsonElement, bool, bool> take, CancellationToken cancellationToken)
    {
        Problem = "";
        Gap = "";
        try
        {
            LogFile.CheckReadable(folder);
            string[] names = Names();
            Part? moving = parts.GetValueOrDefault(active);
            string? before = null, link = null, oldestLink = null;
            string partial = "", trouble = "";
            bool checkAgain = read && time.GetElapsedTime(checkedAt) >= CheckAgain;
            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, name);
                using FileStream file = LogFile.OpenRead(path);
                DateTime changed = File.GetLastWriteTimeUtc(path);
                long length = file.Length;
                Part? kept = parts.GetValueOrDefault(name);
                if (kept is null && name != active && moving is not null && Fits(file, moving))
                {
                    kept = moving;
                    moving = null;
                    parts.Remove(active);
                    parts[name] = kept;
                }

                if (kept is { Scan.Number: 0 })
                {
                    kept = Known(file) ?? kept;
                }

                if (kept is not null && !Starts(file, kept))
                {
                    former.Enqueue(kept);
                    if (former.Count > MostFormer)
                    {
                        former.Dequeue();
                    }

                    kept = Known(file);
                    if (read)
                    {
                        trouble = $"{name}: the file was replaced by another one.";
                    }
                }

                if (kept is null || kept.Length != length || kept.Changed != changed || name == active)
                {
                    bool fits = kept is not null && Fits(file, kept);
                    bool append = fits && !kept!.Scan.Refuse && !(name == active && checkAgain) && (length != kept!.Length || changed == kept.Changed);
                    long skip = kept?.Taken ?? 0;
                    long taken = skip;
                    bool bad = kept?.Bad ?? false;
                    bool linked = before is null || link is null || kept is not null && kept.Scan.Link == link;
                    LogChain.ScanResult scan = LogChain.Scan(file, (line, proven) =>
                    {
                        if (!proven)
                        {
                            return;
                        }

                        string code = AlarmFacts.Text(line, "event");
                        if (code == "WEB-0904" && line.GetProperty("n").GetInt64() <= 2)
                        {
                            linked |= AlarmFacts.Text(line, "detail") == link;
                        }

                        if (linked && code == "WEB-0905")
                        {
                            string detail = AlarmFacts.Text(line, "detail");
                            string last = detail[(detail.LastIndexOf(' ') + 1)..];
                            if (string.CompareOrdinal(last, deletedThrough) > 0)
                            {
                                deletedThrough = last;
                            }
                        }

                        if (linked && (kept is null || fits) && line.GetProperty("n").GetInt64() > skip)
                        {
                            bad |= !take(line, read);
                            taken = line.GetProperty("n").GetInt64();
                        }
                    }, append ? kept?.Scan : null, readUnproven: false, cancellationToken);
                    if (kept is not null && !fits)
                    {
                        return Fail($"{name}: a line was changed, removed or added by hand.");
                    }

                    kept = new(scan, changed, length, Anchor(file, 0, scan.End), Anchor(file, Math.Max(0, scan.End - 128), scan.End), taken, bad);
                    parts[name] = kept;
                }

                LogChain.ScanResult found = kept.Scan;
                oldestLink ??= before is null ? found.Link : null;
                string wrong = found.Refuse ? string.Create(CultureInfo.InvariantCulture, $"{name}: line {found.FirstBad} was changed, removed or added by hand.")
                    : kept.Bad ? $"{name}: a line has invalid alarm data or an unreadable time."
                    : found.DamageDetail is not null && name != active ? $"{name}: the last line was cut off."
                    : "";
                if (wrong.Length > 0)
                {
                    if (name == active)
                    {
                        return Fail(wrong);
                    }

                    trouble = trouble.Length > 0 ? trouble : wrong;
                    before = name;
                    link = null;
                    continue;
                }

                if (found.DamageDetail is not null)
                {
                    partial = $"{name}: the last line was cut off.";
                    if (name != active || !found.NeedsEnd)
                    {
                        return Fail(partial);
                    }
                }

                if (before is not null && link is not null && found.Link != link)
                {
                    if (name == active && found.Number == 0)
                    {
                        return Moving(partial.Length > 0 ? partial : $"{name} does not yet continue {before}.");
                    }

                    return Fail($"{name} does not continue {before}. A file between them was changed or removed.");
                }

                before = name;
                link = LogArchive.Link(name, found.Chain);
            }

            if (!names.SequenceEqual(Names()))
            {
                return Moving($"The files around {active} are changing.");
            }

            bool hasActive = names.Contains(active, StringComparer.Ordinal);
            if (!hasActive && (sawActive || names.Length > 0))
            {
                return Moving($"{active} is missing.");
            }

            foreach (string gone in parts.Keys.Except(names, StringComparer.Ordinal).ToArray())
            {
                parts.Remove(gone);
            }

            if (!read || checkAgain)
            {
                checkedAt = time.GetTimestamp();
            }

            read = true;
            sawActive |= hasActive;
            if (oldestLink is not null && (oldestLink.Split(' ', ',') is not ["after", { Length: > 0 } older, ..]
                || string.CompareOrdinal(older, deletedThrough) > 0))
            {
                Gap = oldestLink;
            }

            Problem = trouble;
            return partial.Length > 0 ? Moving(partial) : hasActive ? TailResult.Whole : TailResult.Missing;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return sawActive ? Moving($"{active} is missing.") : TailResult.Missing;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Fail(error.Message.Replace(folder, ".", StringComparison.Ordinal));
        }
    }

    private TailResult Fail(string reason)
    {
        Problem = reason;
        return TailResult.Broken;
    }

    private TailResult Moving(string reason)
    {
        Problem = reason;
        return TailResult.Moving;
    }

    private string[] Names() =>
        [.. LogArchive.List(folder).Select(static part => part.Name), .. File.Exists(Path.Combine(folder, active)) ||
            new FileInfo(Path.Combine(folder, active)).LinkTarget is not null ? new[] { active } : []];

    private Part? Known(FileStream file) => former.FirstOrDefault(part => part.Scan.Number > 0 && Fits(file, part));

    private static bool Starts(FileStream file, Part part) =>
        file.Length >= part.First.Length && Anchor(file, 0, part.Scan.End).AsSpan().SequenceEqual(part.First);

    private static bool Fits(FileStream file, Part part) =>
        file.Length >= part.Scan.End && Anchor(file, 0, part.Scan.End).AsSpan().SequenceEqual(part.First)
        && Anchor(file, Math.Max(0, part.Scan.End - 128), part.Scan.End).AsSpan().SequenceEqual(part.Last);

    private static byte[] Anchor(FileStream file, long start, long end)
    {
        file.Position = start;
        byte[] bytes = new byte[Math.Min(128, end - start)];
        file.ReadExactly(bytes);
        return bytes;
    }

    private sealed record Part(LogChain.ScanResult Scan, DateTime Changed, long Length, byte[] First, byte[] Last, long Taken, bool Bad);
}

internal enum TailResult
{
    Missing,
    Whole,
    Broken,
    Moving,
}
