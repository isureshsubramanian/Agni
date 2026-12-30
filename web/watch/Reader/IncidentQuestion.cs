namespace AgniWatch.Reader;

internal sealed class IncidentQuestion(DateTimeOffset from, DateTimeOffset to, Wording wording) : ILogQuestion
{
    private const int MostRows = 50;
    private readonly Tally<EventKind> kinds = new();
    private readonly Tally<string> people = new();
    private readonly Tally<string> places = new();
    private readonly Tally<string> versions = new();
    private readonly List<LogRecord> first = [];
    private long serious;
    private long seriousLines;
    private bool early;
    private long requests;
    private long grouped;
    private long unproven;

    public void Take(LogRecord record)
    {
        if (!record.IsSince(from) || record.Time > to)
        {
            return;
        }

        early |= record.Time < from;
        kinds.Add(record.Kind, record.Times);
        versions.Add(record.Version, record.Times);
        requests += record.IsRequest ? record.Times : 0;
        grouped += record.IsGroup ? record.Times : 0;
        unproven += record.Proven ? 0 : 1;
        if (record.Who.Length > 0)
        {
            people.Add(record.Who, record.Times);
        }

        if (record.Kind.Weight < Weight.Warning)
        {
            return;
        }

        serious += record.Times;
        seriousLines++;
        places.Add(record.From.Length > 0 ? record.From : "(the computer itself)", record.Times);
        if (first.Count < MostRows)
        {
            first.Add(record);
        }
    }

    public LogAnswer Tell(LogState state)
    {
        string title = $"Incident report, {wording.Time(from)} to {wording.Time(to)}";
        List<string> unknown =
        [
            "Which stored data was seen or taken: the log does not record this yet. It comes with the database step.",
            "Whether a person did it themselves or somebody used their key.",
        ];
        if (state.First is null || state.First > from)
        {
            unknown.Add(state.First is { } begin ? $"What happened before {wording.Time(begin)}: the log begins there." : "Everything: the log is empty.");
        }

        if (grouped > 0)
        {
            unknown.Add($"The numbers of {grouped} requests that were only counted.");
        }

        if (unproven > 0)
        {
            unknown.Add($"Whether {unproven} lines are true: they stand in a damaged part of the log.");
        }

        AnswerPart open = new("What is NOT known", [""], [.. unknown.Select(static one => (IReadOnlyList<AnswerCell>)[new AnswerCell(one)])]);
        if (kinds.Total == 0)
        {
            return new LogAnswer(title + ": nothing in the log", false, [open], [])
            { NotKnown = title + ": what happened is not known" };
        }

        List<string> notes = [];
        if (early)
        {
            notes.Add("A counted group began up to 10 seconds before the start time. It is included.");
        }

        if (seriousLines > first.Count)
        {
            notes.Add($"Only the first {first.Count} of {seriousLines} lines with warnings and alarms are shown.");
        }

        LogRecord? start = first.MinBy(static one => one.Time);
        return new LogAnswer(title, true,
            [
                Wording.Facts("In short",
                    ("First warning", new(start is null ? state.Whole ? "none" : Wording.NoneSeen : $"{wording.Time(start.Time)}, {start.Kind.Meaning}")),
                    ("Requests", Wording.Cell(requests)),
                    ("Warnings, alarms", Wording.Cell(serious)),
                    ("People signed in then", new(people.TooLowBy > 0 ? $"more than {people.Different}" : $"{people.Different}")),
                    ("Versions", Wording.Foreign(string.Join(", ", versions.Largest().Take(5).Select(static one => one.Key))))),
                new AnswerPart("What happened, counted", ["times", "what"], [.. kinds.Largest().Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), new(one.Key.Meaning)])]),
                Table("Signed-in people in this time", "person", people),
                Table("Warnings and alarms came from", "network address", places),
                new AnswerPart("Warnings and alarms in order", ["time", "request", "times", "what", "who", "address", "detail"],
                    [.. first.OrderBy(static one => one.Time).Select(one => (IReadOnlyList<AnswerCell>)
                        [new(wording.Time(one.Time)), Wording.Foreign(one.Request), Wording.Cell(one.Times), new(one.Kind.Meaning), Wording.Foreign(one.Who), Wording.Foreign(one.Address), Wording.Foreign(one.Detail)])]),
                open,
            ], notes);
    }

    private static AnswerPart Table(string heading, string column, Tally<string> tally) =>
        new(tally.Heading(heading, MostRows), ["times", column], [.. tally.Largest().Take(MostRows).Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), Wording.Foreign(one.Key)])]);
}
