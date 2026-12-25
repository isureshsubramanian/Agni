namespace Agni.Web;

public sealed class OutgoingCallException : Exception
{
    internal OutgoingCallException(string message, OutgoingFailure failure, int status = 0) : base(message)
    {
        Failure = failure;
        Status = status;
    }

    public OutgoingFailure Failure { get; }

    public int Status { get; }
}
