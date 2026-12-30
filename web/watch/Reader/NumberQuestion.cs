namespace AgniWatch.Reader;

internal sealed class NumberQuestion(string number, Wording wording) : ILogQuestion
{
    private const int MostGroups = 5;
    private readonly List<LogRecord> found = [];
    private readonly Queue<LogRecord> groups = new();

    public void Take(LogRecord record)
    {
        if (record.Request == number && found.Count < 100)
        {
            found.Add(record);
        }
        else if (record.IsGroup)
        {
            groups.Enqueue(record);
            if (groups.Count > MostGroups)
            {
                groups.Dequeue();
            }
        }
    }

    public LogAnswer Tell(LogState state)
    {
        if (found.Count > 0)
        {
            return new LogAnswer($"Request {number}", true, [.. found.Select(Tell)], []);
        }

        List<string> notes = [$"The log holds {state.Lines} lines, {wording.Span(state)}. Anything older is gone.", "Please check the number: the letters I, L, O and U and the digits 0 and 1 are never used."];
        List<AnswerPart> parts = [];
        if (groups.Count > 0)
        {
            notes.Add("When the same thing happens more than 5 times in 10 seconds, the log keeps only a count for the rest, without their numbers. This request may be one of them.");
            parts.Add(new AnswerPart("The newest counted groups", ["around", "times", "what", "address"],
                [.. groups.Reverse().Select(one => (IReadOnlyList<AnswerCell>)[new(wording.Time(one.Time)), Wording.Cell(one.Times), new(one.Kind.Meaning), Wording.Foreign(Wording.Address(one))])]));
        }

        return new LogAnswer($"Request {number} is not in the log.", false, parts, notes)
        { NotKnown = $"Request {number} was not found, but not the whole log could be read or trusted." };
    }

    private AnswerPart Tell(LogRecord one)
    {
        (string often, string todo) = Explain.Of(one.Kind);
        return Wording.Facts("",
            ("What happened", new(Wording.Event(one.Kind))),
            ("When", new(wording.Time(one.Time))),
            ("Address", Wording.Foreign(Wording.Address(one))),
            ("Who", Wording.Foreign(Wording.Who(one.Who))),
            ("From", Wording.Foreign(one.From)),
            ("Answer", new(one.IsRequest ? $"{one.Status}, after {one.Milliseconds} ms" : "")),
            ("Detail", Wording.Foreign(one.Detail)),
            ("Usually means", new(often)),
            ("What to do", new(todo)),
            ("Version", Wording.Foreign(one.Version)),
            ("Proven", new(one.Proven ? "" : "No. This line stands in a damaged part of the log.")));
    }
}
