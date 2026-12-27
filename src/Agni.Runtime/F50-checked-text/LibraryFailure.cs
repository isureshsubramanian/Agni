namespace Agni.Runtime;

public sealed class LibraryFailure(string kind, string message)
{
    public string Kind { get; } = kind;

    public string Message { get; } = message;
}
