namespace AgniWatch.Reader;

internal sealed class PersonQuestion(string person, DateTimeOffset since, int days, Wording wording) : ILogQuestion
{
    internal const int MostRows = 200;
    private readonly Queue<LogRecord> newest = new();
    private readonly Tally<string> others = new();
    private long lines;
    private long requests;

    public void Take(LogRecord record)
    {
        if (!record.IsSince(since))
        {
            return;
        }

        if (record.Who != person)
        {
            if (record.Who.Length > 0)
            {
                others.Add(record.Who, 1);
            }

            return;
        }

        lines++;
        requests += record.IsRequest ? record.Times : 0;
        newest.Enqueue(record);
        if (newest.Count > MostRows)
        {
            newest.Dequeue();
        }
    }

    public LogAnswer Tell(LogState state)
    {
        List<string> notes = [];
        if (state.First is { } first && first > since)
        {
            notes.Add($"The log only begins at {wording.Time(first)}.");
        }

        if (lines == 0)
        {
            string[] seen = [.. others.Largest().Take(10).Select(static one => one.Key)];
            return new LogAnswer($"Nothing in the log about {person} in the last {days} days.", false,
                seen.Length == 0 ? [] : [new AnswerPart(others.Heading("People who are in the log", 10), ["who"], [.. seen.Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Foreign(one)])])], notes)
            { NotKnown = $"What {person} did in the last {days} days is not known." };
        }

        if (lines > newest.Count)
        {
            notes.Add($"Only the newest {newest.Count} of {lines} lines are shown.");
        }

        if (newest.Any(static one => one.IsGroup))
        {
            notes.Add("A line with a count stands for that many equal requests within 10 seconds. The time is the time of the first one of them.");
        }

        notes.Add("A number such as person 1 is a place in the list of people. If that list was changed, the same number may be somebody else.");
        notes.Add("The log shows what was asked and answered, not yet which stored data was seen. That comes with the database step.");
        return new LogAnswer($"{person} in the last {days} days: {requests} requests", true,
            [
                new AnswerPart("", ["time", "request", "times", "answer", "address", "what", "detail"],
                    [.. newest.OrderBy(static one => one.Time).Select(one => (IReadOnlyList<AnswerCell>)
                        [new(wording.Time(one.Time)), Wording.Foreign(one.Request), Wording.Cell(one.Times), Wording.Cell(one.Status), Wording.Foreign(Wording.Address(one)), new(one.Kind.Meaning), Wording.Foreign(one.Detail)])]),
            ], notes);
    }
}
