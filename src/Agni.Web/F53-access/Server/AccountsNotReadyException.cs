namespace Agni.Web.Access;

public sealed class AccountsNotReadyException : Exception
{
    public AccountsNotReadyException()
    {
    }

    public AccountsNotReadyException(string message) : base(message)
    {
    }

    public AccountsNotReadyException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
