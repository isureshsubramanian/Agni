namespace AgniWatch.Reader;

internal sealed class CompareQuestion(string? older, string? newer, Wording wording) : ILogQuestion
{
    private const int MostVersions = 1_000;
    private const int Few = 100;
    private const double Clear = 3;
    private const int Rare = 3;
    private readonly Dictionary<string, Numbers> versions = new(StringComparer.Ordinal);
    private readonly List<string> order = [];
    private bool forgotten;

    public void Take(LogRecord record)
    {
        if (!versions.TryGetValue(record.Version, out Numbers? numbers))
        {
            if (versions.Count == MostVersions)
            {
                versions.Remove(order[0]);
                order.RemoveAt(0);
                forgotten = true;
            }

            numbers = new Numbers { First = record.Time };
            versions.Add(record.Version, numbers);
        }

        if (order.Count == 0 || order[^1] != record.Version)
        {
            numbers.Runs++;
            order.Remove(record.Version);
            order.Add(record.Version);
        }

        numbers.Last = record.Time;
        numbers.Requests += record.IsRequest ? record.Times : 0;
        ReleaseOutcome outcome = Events.ForRelease(record.Kind.Number, record.Status);
        if (outcome != ReleaseOutcome.Excluded && record.Proven)
        {
            numbers.Comparable += record.Times;
            numbers.Failed += outcome == ReleaseOutcome.Failed ? record.Times : 0;
        }

        if (record.Kind == Events.CopyEnded && outcome == ReleaseOutcome.Excluded)
        {
            numbers.OtherCopies += record.Times;
        }
        else if (record.Kind == Events.ProgramFailed && outcome == ReleaseOutcome.Excluded)
        {
            numbers.OtherErrors += record.Times;
        }
        else
        {
            numbers.Kinds.Add(record.Kind, record.Times);
        }

        if (record.IsRequest && !record.IsGroup)
        {
            numbers.Timed++;
            numbers.Milliseconds += record.Milliseconds;
        }
    }

    public LogAnswer Tell(LogState state)
    {
        List<string> notes = forgotten ? [$"There are more than {MostVersions} versions. Only the newest are known here."] : [];
        string? before = older ?? (order.Count > 1 ? order[^2] : null);
        string? after = newer ?? (order.Count > 1 ? order[^1] : null);
        if (before is null || after is null || !versions.TryGetValue(before, out Numbers? old) || !versions.TryGetValue(after, out Numbers? now))
        {
            notes.Add("Write a line such as  version = 1.4.2  into web.settings, and raise it with each new version of your website.");
            return new LogAnswer(order.Count > 1 ? "One of these versions is not in the log." : "There is only one version in the log, so there is nothing to compare.", false,
                [new AnswerPart("Versions in the log, the newest last", ["version", "first seen", "requests"],
                    [.. order.TakeLast(20).Select(one => (IReadOnlyList<AnswerCell>)[Wording.Foreign(one), new(wording.Time(versions[one].First)), Wording.Cell(versions[one].Requests)])])],
                notes);
        }

        if (old.Comparable < 50 || now.Comparable < 50)
        {
            notes.Add("There are too few comparable requests to judge this release.");
        }

        notes.Add("The release warning uses comparable requests. These are recorded answers and requests with a server failure. Refusals and visitor departures are excluded.");
        if (old.Requests < Few || now.Requests < Few)
        {
            notes.Add($"One version has fewer than {Few} requests. That is too little for a good comparison.");
        }

        if (old.Runs > 1 || now.Runs > 1)
        {
            notes.Add("One of these versions ran more than once. All its times are counted together.");
        }

        notes.Add("The average time holds only requests that were written one by one, not the counted groups.");
        return new LogAnswer("What is different between two versions", true,
            [
                new AnswerPart("", ["", "before", "after"],
                    [
                        [new("version"), Wording.Foreign(before), Wording.Foreign(after)],
                        [new("first seen"), new(wording.Time(old.First)), new(wording.Time(now.First))],
                        [new("last seen"), new(wording.Time(old.Last)), new(wording.Time(now.Last))],
                        [new("requests"), Wording.Cell(old.Requests), Wording.Cell(now.Requests)],
                        [new("average time"), new(old.Average), new(now.Average)],
                        [new("comparable requests"), Wording.Cell(old.Comparable), Wording.Cell(now.Comparable)],
                        [new("failed comparable requests"), Wording.Cell(old.Failed), Wording.Cell(now.Failed)],
                        [new("other copy endings"), Wording.Cell(old.OtherCopies), Wording.Cell(now.OtherCopies)],
                        [new("other program errors"), Wording.Cell(old.OtherErrors), Wording.Cell(now.OtherErrors)],
                    ]),
                new AnswerPart("How often, for each 1,000 requests", ["before", "after", "change", "what"],
                    [.. old.Kinds.Largest().Concat(now.Kinds.Largest()).Select(static one => one.Key).Distinct()
                        .Where(static kind => kind == Events.Answered || kind.Weight != Weight.Info || Explain.IsRefusal(kind))
                        .OrderBy(static kind => kind.Number).Select(kind => Row(kind, old, now))]),
            ], notes);
    }

    private static IReadOnlyList<AnswerCell> Row(EventKind kind, Numbers old, Numbers now)
    {
        long before = old.Kinds[kind], after = now.Kinds[kind];
        if (old.Requests == 0 || now.Requests == 0)
        {
            return [new($"{before} times"), new($"{after} times"), new("not comparable"), new(kind.Meaning)];
        }

        double was = (double)before / old.Requests, rate = (double)after / now.Requests;
        double both = (double)(before + after) / (old.Requests + now.Requests);
        double chance = Math.Sqrt(both * (both < 1 ? 1 - both : 1) * (1.0 / old.Requests + 1.0 / now.Requests));
        string change = (before, after) switch
        {
            (0, < Rare) or (< Rare, 0) => "too rare to say",
            (0, _) => "NEW",
            (_, 0) => "gone",
            _ when rate - was > Clear * chance => "MORE",
            _ when was - rate > Clear * chance => "less",
            _ => "no clear difference",
        };
        return [new(Rate(was)), new(Rate(rate)), new(change), new(kind.Meaning)];
    }

    private static string Rate(double rate) => FormattableString.Invariant($"{1000 * rate:0.0}");

    private sealed class Numbers
    {
        public DateTimeOffset First { get; init; }
        public DateTimeOffset Last { get; set; }
        public int Runs { get; set; }
        public long Requests { get; set; }
        public long Comparable { get; set; }
        public long Failed { get; set; }
        public long OtherCopies { get; set; }
        public long OtherErrors { get; set; }
        public long Timed { get; set; }
        public long Milliseconds { get; set; }
        public Tally<EventKind> Kinds { get; } = new();
        public string Average => Timed == 0 ? "not known" : $"{Milliseconds / Timed} ms";
    }
}
