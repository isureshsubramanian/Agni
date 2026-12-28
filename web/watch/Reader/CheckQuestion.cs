namespace AgniWatch.Reader;

internal sealed class CheckQuestion(Wording wording) : ILogQuestion
{
    private long lost;

    public void Take(LogRecord record) => lost += record.Kind == Events.LogResumed ? record.Times : 0;

    public LogAnswer Tell(LogState state)
    {
        List<string> notes = [.. state.Notes];
        if (lost > 0)
        {
            notes.Add($"While the log could not be written, up to {lost} events were lost. The website wrote this down itself.");
        }

        notes.Add("If somebody cut off the newest lines, this check cannot see it. A copy on another computer will close this hole in a later step.");
        return new LogAnswer(state.Damage.Count == 0 ? "The log is whole." : "The log is DAMAGED.", state.Lines > 0,
            [Wording.Facts("", ("Lines", Wording.Cell(state.Lines)), ("Time", new(wording.Span(state))))], notes);
    }
}
