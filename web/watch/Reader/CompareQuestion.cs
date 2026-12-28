namespace AgniWatch.Reader;

internal sealed class CompareQuestion(string? older, string? newer, Wording wording) : ILogQuestion
{
    private const int MostVersions = 1_000;
    private const int Few = 100;
    private readonly Dictionary<string, Numbers> versions = new(StringComparer.Ordinal);
    private readonly List<string> order = [];

    public void Take(LogRecord record)
    {
        if (!versions.TryGetValue(record.Version, out Numbers? numbers))
        {
            if (versions.Count == MostVersions)
            {
                return;
            }

            numbers = new Numbers { First = record.Time };
            versions.Add(record.Version, numbers);
            order.Add(record.Version);
        }

        numbers.Last = record.Time;
        numbers.Requests += record.IsRequest ? record.Times : 0;
        numbers.Kinds.Add(record.Kind, record.Times);
        if (record.IsRequest && !record.IsGroup)
        {
            numbers.Timed++;
            numbers.Milliseconds += record.Milliseconds;
        }
    }

    public LogAnswer Tell(LogState state)
    {
        string? before = older ?? (order.Count > 1 ? order[^2] : null);
        string? after = newer ?? (order.Count > 1 ? order[^1] : null);
        if (before is null || after is null || !versions.TryGetValue(before, out Numbers? old) || !versions.TryGetValue(after, out Numbers? now))
        {
            return new LogAnswer(order.Count > 1 ? "One of these versions is not in the log." : "There is only one version in the log, so there is nothing to compare.", false,
                [new AnswerPart("Versions in the log", ["version", "first seen", "requests"],
                    [.. order.TakeLast(20).Select(one => (IReadOnlyList<AnswerCell>)[Wording.Foreign(one), new(wording.Time(versions[one].First)), Wording.Cell(versions[one].Requests)])])],
                ["Write a line such as  version = 1.4.2  into web.settings, and raise it with each new version of your website."]);
        }

        List<string> notes = [];
        if (old.Requests < Few || now.Requests < Few)
        {
            notes.Add($"One version has fewer than {Few} requests. The difference may be chance.");
        }

        if (now.First < old.First)
        {
            notes.Add("The second version was seen before the first one.");
        }

        return new LogAnswer("What is different between two versions", true,
            [
                new AnswerPart("", ["", "before", "after"],
                    [
                        [new("version"), Wording.Foreign(before), Wording.Foreign(after)],
                        [new("first seen"), new(wording.Time(old.First)), new(wording.Time(now.First))],
                        [new("last seen"), new(wording.Time(old.Last)), new(wording.Time(now.Last))],
                        [new("requests"), Wording.Cell(old.Requests), Wording.Cell(now.Requests)],
                        [new("average time"), new(old.Average), new(now.Average)],
                    ]),
                new AnswerPart("How often, for each 1,000 requests", ["before", "after", "change", "what"],
                    [.. old.Kinds.Largest().Concat(now.Kinds.Largest()).Select(static one => one.Key).Distinct()
                        .OrderBy(static kind => kind.Number).Select(kind => Row(kind, old, now))]),
            ], notes);
    }

    private static IReadOnlyList<AnswerCell> Row(EventKind kind, Numbers old, Numbers now)
    {
        long before = old.Kinds[kind], after = now.Kinds[kind];
        double was = 1000.0 * before / Math.Max(1, old.Requests), rate = 1000.0 * after / Math.Max(1, now.Requests);
        string change = (before, after) switch
        {
            (0, _) => "NEW",
            (_, 0) => "gone",
            _ when after >= 5 && rate >= 2 * was => "MORE",
            _ when before >= 5 && 2 * rate <= was => "less",
            _ => "about the same",
        };
        return [new(Rate(was)), new(Rate(rate)), new(change), new(kind.Meaning)];
    }

    private static string Rate(double rate) => FormattableString.Invariant($"{rate:0.0}");

    private sealed class Numbers
    {
        public DateTimeOffset First { get; init; }
        public DateTimeOffset Last { get; set; }
        public long Requests { get; set; }
        public long Timed { get; set; }
        public long Milliseconds { get; set; }
        public Tally<EventKind> Kinds { get; } = new();
        public string Average => Timed == 0 ? "not known" : $"{Milliseconds / Timed} ms";
    }
}
