namespace Agni.Runtime;

public abstract class AgniOption<T> : IAgniData
{
    private protected AgniOption()
    {
    }
}

public sealed class AgniSome<T> : AgniOption<T>
{
    public AgniSome(T value)
    {
        Value = value;
    }

    public T Value { get; }
}

public sealed class AgniNone<T> : AgniOption<T>
{
}

public abstract class AgniResult<T, TError> : IAgniData
{
    private protected AgniResult()
    {
    }
}

public sealed class AgniOk<T, TError> : AgniResult<T, TError>
{
    public AgniOk(T value)
    {
        Value = value;
    }

    public T Value { get; }
}

public sealed class AgniErr<T, TError> : AgniResult<T, TError>
{
    public AgniErr(TError error)
    {
        Error = error;
    }

    public TError Error { get; }
}

public abstract class AgniResult<TError> : IAgniData
{
    private protected AgniResult()
    {
    }
}

public sealed class AgniOk<TError> : AgniResult<TError>
{
}

public sealed class AgniErr<TError> : AgniResult<TError>
{
    public AgniErr(TError error)
    {
        Error = error;
    }

    public TError Error { get; }
}
