namespace AgniWeb.Tool;

internal sealed class NotBuiltException : Exception
{
    public NotBuiltException()
    {
    }

    public NotBuiltException(string message) : base(message)
    {
    }

    public NotBuiltException(string message, Exception inner) : base(message, inner)
    {
    }
}
