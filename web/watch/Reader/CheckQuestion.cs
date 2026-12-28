namespace AgniWatch.Reader;

internal sealed class CheckQuestion(Wording wording) : ILogQuestion
{
    private bool running;
    private long unclosed;

    public static string TitleOf(bool any, IReadOnlyList<string> damage, IReadOnlyList<string> gaps) =>
        damage.Count > 0 ? "The log is DAMAGED."
        : !any ? "The log is empty."
        : gaps.Count > 0 ? "The log has gaps or wrong times."
        : "The log is whole, as far as this can be seen.";

    public void Take(LogRecord record)
    {
        if (record.Kind == Events.Started)
        {
            unclosed += running ? 1 : 0;
            running = true;
        }
        else if (record.Kind == Events.Stopped || record.Kind == Events.AskedToStop)
        {
            running = false;
        }
    }

    public LogAnswer Tell(LogState state)
    {
        List<string> notes = [];
        if (unclosed > 0)
        {
            notes.Add($"Without writing that it stopped, the website ended this often: {unclosed}. This happens after a crash, and in older versions after Ctrl+C. Its last moments may be missing.");
        }

        if (state.OlderDeleted)
        {
            notes.Add("Older log files were deleted as planned, because their time was over.");
        }

        notes.Add("What this check cannot see: newest lines that were cut off, a log or a list of questions that was removed and started again before the next check, and a log that was rewritten completely by somebody who may write in the log folder. A copy on another computer will close this hole in a later step.");
        return new LogAnswer(TitleOf(state.Lines > 0, state.Damage, state.Gaps), state.Lines > 0,
            [Wording.Facts("", ("Lines", Wording.Cell(state.Lines)), ("Time", new(wording.Span(state))))], notes);
    }
}
