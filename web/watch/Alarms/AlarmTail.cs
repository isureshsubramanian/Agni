using System.Text.Json;

namespace AgniWatch.Alarms;

internal sealed class AlarmTail(string folder, TimeProvider time, string active = LogFile.Name)
{
    private readonly Dictionary<string, Part> parts = new(StringComparer.Ordinal);
    private static readonly TimeSpan CheckAgain = TimeSpan.FromMinutes(1);
    private bool read;
    private string deletedThrough = "";
    private long checkedAt;

    public TailResult Read(Func<JsonElement, bool, bool> take, CancellationToken cancellationToken)
    {
        try
        {
            if (new DirectoryInfo(folder).LinkTarget is not null)
            {
                return TailResult.Broken;
            }

            LogFile.CheckReadable(folder);
            string[] names = Names();
            Part? moving = parts.GetValueOrDefault(active);
            string? before = null, link = null, oldestLink = null;
            bool broken = false;
            bool checkAgain = read && time.GetElapsedTime(checkedAt) >= CheckAgain;
            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(folder, name);
                using FileStream file = LogFile.OpenRead(path);
                FileInfo info = new(path);
                DateTime changed = info.LastWriteTimeUtc;
                long length = file.Length;
                Part? kept = parts.GetValueOrDefault(name);
                if (kept is null && name != active && moving is not null && Fits(file, moving))
                {
                    kept = moving;
                    moving = null;
                    parts.Remove(active);
                }

                if (kept is null || kept.Length != length || kept.Changed != changed || name == active)
                {
                    bool fits = kept is not null && Fits(file, kept);
                    bool verifyAll = name == active && checkAgain;
                    bool same = fits && !verifyAll && (length != kept!.Length || changed == kept.Changed);
                    long skip = fits && !same ? kept!.Scan.Number : 0;
                    bool fresh = same || read && kept is null;
                    bool bad = fits && kept!.Bad;
                    LogChain.ScanResult scan = LogChain.Scan(file, (line, proven) =>
                    {
                        if (!proven)
                        {
                            return;
                        }

                        if (AlarmFacts.Text(line, "event") == "WEB-0905")
                        {
                            string detail = AlarmFacts.Text(line, "detail");
                            string last = detail[(detail.LastIndexOf(' ') + 1)..];
                            if (string.CompareOrdinal(last, deletedThrough) > 0)
                            {
                                deletedThrough = last;
                            }
                        }

                        if (skip == 0 || line.GetProperty("n").GetInt64() > skip)
                        {
                            bad |= !take(line, fresh);
                        }
                    }, same ? kept?.Scan : null, readUnproven: false, cancellationToken);
                    kept = new(scan, changed, length, Anchor(file, 0, scan.End), Anchor(file, Math.Max(0, scan.End - 128), scan.End), bad);
                    parts[name] = kept;
                }

                LogChain.ScanResult found = kept.Scan;
                if (before is null)
                {
                    oldestLink = found.Link;
                }

                if (name == active && before is not null && found is { Number: 0, FirstBad: null })
                {
                    return TailResult.Moving;
                }

                broken |= kept.Bad || found.Refuse || found.DamageDetail is not null || before is not null && found.Link != link;
                before = name;
                link = LogArchive.Link(name, found.Chain);
            }

            foreach (string gone in parts.Keys.Except(names, StringComparer.Ordinal).ToArray())
            {
                parts.Remove(gone);
            }

            bool hasActive = names.Contains(active, StringComparer.Ordinal);
            if (!names.SequenceEqual(Names()))
            {
                return TailResult.Moving;
            }

            if (hasActive && (!read || checkAgain))
            {
                checkedAt = time.GetTimestamp();
            }

            read |= hasActive;
            bool gap = oldestLink is not null && (oldestLink.Split(' ', ',') is not ["after", { Length: > 0 } older, ..]
                || string.CompareOrdinal(older, deletedThrough) > 0);
            return broken || gap ? TailResult.Broken : hasActive ? TailResult.Whole : TailResult.Missing;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return TailResult.Missing;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return TailResult.Broken;
        }
    }

    private string[] Names() =>
        [.. LogArchive.List(folder).Select(static part => part.Name), .. File.Exists(Path.Combine(folder, active)) ||
            new FileInfo(Path.Combine(folder, active)).LinkTarget is not null ? new[] { active } : []];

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

    private sealed record Part(LogChain.ScanResult Scan, DateTime Changed, long Length, byte[] First, byte[] Last, bool Bad);
}

internal enum TailResult
{
    Missing,
    Whole,
    Broken,
    Moving,
}
