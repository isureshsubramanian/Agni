namespace AgniWatch.Reader;

internal sealed class CheckQuestion(Wording wording) : ILogQuestion
{
    public void Take(LogRecord record)
    {
    }

    public LogAnswer Tell(LogState state)
    {
        string title = state.Lines == 0 ? "The log is empty."
            : state.Damage.Count > 0 ? "The log is DAMAGED."
            : state.Gaps.Count > 0 ? "The log has gaps."
            : "The log is whole, as far as this can be seen.";
        List<string> notes = [];
        if (state.OlderDeleted)
        {
            notes.Add("Older log files were deleted as planned, because their time was over.");
        }

        notes.Add("What this check cannot see: newest lines that were cut off, and a log that was rewritten completely by somebody who may write in the log folder. A copy on another computer will close this hole in a later step.");
        return new LogAnswer(title, state.Lines > 0,
            [Wording.Facts("", ("Lines", Wording.Cell(state.Lines)), ("Time", new(wording.Span(state))))], notes);
    }
}
