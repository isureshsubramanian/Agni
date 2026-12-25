namespace Agni.Web.Access;

public sealed class AccessStorageException : Exception
{
    public AccessStorageException()
    {
    }

    public AccessStorageException(string message) : base(message)
    {
    }

    public AccessStorageException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
