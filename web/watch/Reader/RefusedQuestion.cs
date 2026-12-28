namespace AgniWatch.Reader;

internal sealed class RefusedQuestion(DateTimeOffset since, int days, Wording wording) : ILogQuestion
{
    private const int MostRows = 20;
    private const int MostPlaces = 5;
    private const int ManyInAnHour = 50;
    private const int ManyInAll = 200;
    private readonly Tally<EventKind> kinds = new();
    private readonly Tally<(EventKind Kind, string Address, string Detail)> reasons = new();
    private readonly Tally<string> places = new();
    private readonly Tally<EventKind> signedIn = new();
    private readonly Tally<(EventKind Kind, long Hour)> strangers = new();
    private long requests;
    private long refused;

    public void Take(LogRecord record)
    {
        if (!record.IsSince(since))
        {
            return;
        }

        requests += record.IsRequest ? record.Times : 0;
        if (!Explain.IsRefusal(record.Kind))
        {
            return;
        }

        refused += record.IsRequest ? record.Times : 0;
        kinds.Add(record.Kind, record.Times);
        reasons.Add((record.Kind, record.Address, record.Detail), record.Times);
        places.Add(record.From.Length > 0 ? record.From : "(not known)", record.Times);
        if (record.Who.Length > 0)
        {
            signedIn.Add(record.Kind, record.Times);
        }
        else
        {
            strangers.Add((record.Kind, record.Time.UtcTicks / TimeSpan.TicksPerHour), record.Times);
        }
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
            return new LogAnswer($"Nothing was refused in the last {days} days, out of {requests} requests.", requests > 0, [], notes)
            { NotKnown = $"Whether something was refused in the last {days} days is not known." };
        }

        notes.Add("\"Maybe\" is a guess from the pattern, not a proof.");
        long closed = kinds.Total - refused;
        return new LogAnswer($"What was refused in the last {days} days", true,
            [
                Wording.Facts("",
                    ("Refused requests", Wording.Cell(refused)),
                    ("Requests in all", Wording.Cell(requests)),
                    ("Closed connections", new(closed == 0 ? "" : $"written down {closed} times, each time for one or more connections"))),
                new AnswerPart("By kind", ["times", "what", "maybe", "what to do"],
                    [.. kinds.Largest().Select(one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), new(one.Key.Meaning), new(Guess(one.Key)), new(Explain.Of(one.Key).Do)])]),
                new AnswerPart(reasons.Heading("Reasons", MostRows), ["times", "what", "address", "detail"],
                    [.. reasons.Largest().Take(MostRows).Select(static one => (IReadOnlyList<AnswerCell>)
                        [Wording.Cell(one.Value), new(one.Key.Kind.Meaning), Wording.Foreign(one.Key.Address), Wording.Foreign(one.Key.Detail)])]),
                new AnswerPart(places.Heading("From where", MostPlaces), ["times", "network address"],
                    [.. places.Largest().Take(MostPlaces).Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), Wording.Foreign(one.Key)])]),
            ], notes);
    }

    private string Guess(EventKind kind)
    {
        long most = strangers.Largest().Where(one => one.Key.Kind == kind).Select(static one => one.Value).FirstOrDefault();
        return kind.Number switch
        {
            300 or 310 => "an attack, or an unusual program",
            700 => "an attack through another website, or your own second website",
            401 => "a person tries more than allowed, or a missing role",
            410 => "somebody found a hidden trap key",
            600 => "many visitors, slow visitors, or a flood",
            _ when 2 * signedIn[kind] > kinds[kind] => "own mistake: mostly signed-in people",
            _ when most >= ManyInAnHour => $"an attack: {most} tries by strangers within one hour",
            _ when kinds[kind] - signedIn[kind] >= ManyInAll => $"not clear: {kinds[kind] - signedIn[kind]} tries by strangers, perhaps a slow attack",
            _ => "own mistake or mistyping",
        };
    }
}
