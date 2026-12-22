namespace Agni.AssistAdapter;

internal sealed class AdapterException : Exception
{
    public const int Failed = 1;

    public const int BadRequest = 2;

    public AdapterException()
        : this("the adapter failed", Failed)
    {
    }

    public AdapterException(string message)
        : this(message, Failed)
    {
    }

    public AdapterException(string message, Exception innerException)
        : base(message, innerException)
    {
        ExitCode = Failed;
    }

    public AdapterException(string message, int exitCode)
        : base(message)
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}
