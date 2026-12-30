namespace AgniWatch;

public sealed class LogProblemException : IOException
{
    public LogProblemException()
    {
    }

    public LogProblemException(string message) : base(message)
    {
    }

    public LogProblemException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
