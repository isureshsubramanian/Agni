using System.Globalization;

namespace AgniWatch.Reader;

internal sealed class MonthQuestion(DateOnly month, DateTimeOffset now, Wording wording) : ILogQuestion
{
    private readonly Tally<EventKind> kinds = new();
    private readonly HashSet<DateOnly> days = [];
    private long requests;
    private long refused;

    public void Take(LogRecord record)
    {
        DateOnly day = DayOf(record.Time);
        if (day.Year != month.Year || day.Month != month.Month)
        {
            return;
        }

        days.Add(day);
        kinds.Add(record.Kind, record.Times);
        requests += record.IsRequest ? record.Times : 0;
        refused += record.IsRequest && Explain.IsRefusal(record.Kind) ? record.Times : 0;
    }

    public LogAnswer Tell(LogState state)
    {
        string name = month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        if (kinds.Total == 0)
        {
            return new LogAnswer($"Security report for {name}: nothing in the log", false, [], [])
            { NotKnown = $"Security report for {name}: what happened is not known" };
        }

        List<string> notes = ["This page holds no names, network addresses or other personal data."];
        if (month.AddMonths(1) > DayOf(now))
        {
            notes.Add("The month is not over yet.");
        }

        if (state.First is { } first && DayOf(first) > month)
        {
            notes.Add($"The log begins only on {DayOf(first):yyyy-MM-dd}. Earlier days are missing here.");
        }

        notes.Add("The report shows what the website noticed. An attack that nobody noticed is not in it.");
        long closed = kinds.Largest().Where(static one => Explain.IsRefusal(one.Key)).Sum(static one => one.Value) - refused;
        List<IReadOnlyList<AnswerCell>> alarms = [.. kinds.Largest().Where(static one => Explain.IsAlarm(one.Key))
            .Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), new(one.Key.Meaning), new(Explain.Of(one.Key).Do)])];
        return new LogAnswer($"Security report for {name}", true,
            [
                Wording.Facts("In short",
                    ("Alarms", new(alarms.Count == 0 ? state.Whole ? "none" : Wording.NoneSeen : $"{kinds.Largest().Where(static one => Explain.IsAlarm(one.Key)).Sum(static one => one.Value)}, see below")),
                    ("Requests", Wording.Cell(requests)),
                    ("Answered normally", new(requests == 0 ? "0" : FormattableString.Invariant($"{kinds[Events.Answered]} ({100.0 * kinds[Events.Answered] / requests:0.0} of 100)"))),
                    ("Refused", Wording.Cell(refused)),
                    ("Closed connections", new(closed == 0 ? "" : $"written down {closed} times, each time for one or more connections")),
                    ("Starts of the website", Wording.Cell(kinds[Events.Started])),
                    ("Days with activity", Wording.Cell(days.Count))),
                new AnswerPart("What was refused", ["times", "what", "usually"],
                    [.. kinds.Largest().Where(static one => Explain.IsRefusal(one.Key)).Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Cell(one.Value), new(one.Key.Meaning), new(Explain.Of(one.Key).Often)])]),
                new AnswerPart("Alarms", ["times", "what", "what to do"], alarms),
            ], notes)
        { NotKnown = $"Security report for {name}. It is NOT complete: see the end of this page." };
    }

    private DateOnly DayOf(DateTimeOffset time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, wording.Zone).DateTime);
}
