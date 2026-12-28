namespace AgniWatch.Reader;

internal sealed class RefusedQuestion(DateTimeOffset since, int days, Wording wording) : ILogQuestion
{
    private const int MostRows = 20;
    private readonly Tally<EventKind> kinds = new();
    private readonly Tally<(EventKind Kind, string Address, string Detail)> reasons = new();
    private readonly Tally<string> places = new();
    private readonly Dictionary<EventKind, (long SignedIn, long Strangers)> sides = [];
    private long requests;

    public void Take(LogRecord record)
    {
        if (record.Time < since)
        {
            return;
        }

        requests += record.IsRequest ? record.Times : 0;
        if (!Explain.IsRefusal(record.Kind))
        {
            return;
        }

        kinds.Add(record.Kind, record.Times);
        reasons.Add((record.Kind, record.Address, record.Detail), record.Times);
        places.Add(record.From, record.Times);
        (long signedIn, long strangers) = sides.GetValueOrDefault(record.Kind);
        sides[record.Kind] = record.Who.Length > 0 ? (signedIn + record.Times, strangers) : (signedIn, strangers + record.Times);
    }

    public LogAnswer Tell(LogState state)
    {
        List<string> notes = [];
        if (state.First is { } first && first > since)
        {
            notes.Add($"The log only begins at {wording.Time(first)}.");
        }

        if (kinds.Total == 0)
        {
            return new LogAnswer($"Nothing was refused in the last {days} days, out of {requests} requests.", true, [], notes);
        }

        if (reasons.Others > 0 || places.Others > 0)
        {
            notes.Add("There were more than 10,000 different reasons or networks. The rarest are only in the total.");
        }

        notes.Add("Attack or mistake is a guess from the pattern, not a proof.");
        return new LogAnswer($"Refused in the last {days} days: {kinds.Total}, out of {requests} requests", true,
            [
                new AnswerPart("By kind", ["times", "what", "looks like", "what to do"],
                    [.. kinds.Largest().Select(one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), new(one.Key.Meaning), new(Guess(one.Key)), new(Explain.Of(one.Key).Do)])]),
                new AnswerPart("Most frequent reasons", ["times", "what", "address", "detail"],
                    [.. reasons.Largest().Take(MostRows).Select(static one => (IReadOnlyList<AnswerCell>)
                        [Wording.Cell(one.Value), new(one.Key.Kind.Meaning), Wording.Foreign(one.Key.Address), Wording.Foreign(one.Key.Detail)])]),
                new AnswerPart("From where", ["times", "network address"],
                    [.. places.Largest().Take(5).Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), Wording.Foreign(one.Key.Length > 0 ? one.Key : "(not known)")])]),
            ], notes);
    }

    private string Guess(EventKind kind)
    {
        (long signedIn, long strangers) = sides[kind];
        return kind.Number switch
        {
            300 or 310 or 700 => "attack",
            401 => "a person tries more than allowed, or a missing role",
            _ when signedIn > strangers => "own mistake: mostly signed-in people",
            402 or 400 when strangers >= 50 => "attack: many tries by strangers",
            600 => "many or slow visitors",
            _ => "own mistake or mistyping",
        };
    }
}
