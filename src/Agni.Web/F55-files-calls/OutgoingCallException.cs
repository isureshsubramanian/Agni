namespace Agni.Web;

public sealed class OutgoingCallException : Exception
{
    internal OutgoingCallException(string message) : base(message)
    {
    }
}
