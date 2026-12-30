namespace AgniWatch.Reader;

internal interface ILogQuestion
{
    void Take(LogRecord record);

    LogAnswer Tell(LogState state);
}
