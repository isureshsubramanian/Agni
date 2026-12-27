namespace Agni.Runtime;

public abstract class AgniOption<T> : IAgniData
{
    private protected AgniOption()
    {
    }
}

public sealed class AgniSome<T> : AgniOption<T>, ISharedParts, IAgniDataMetadata<AgniSome<T>>
{
    public AgniSome(T value)
    {
        Value = value;
    }

    public T Value { get; }

    object?[] ISharedParts.SharedParts() => [Value];
}

public sealed class AgniNone<T> : AgniOption<T>, IAgniDataMetadata<AgniNone<T>>
{
}

public abstract class AgniResult<T, TError> : IAgniData
{
    private protected AgniResult()
    {
    }
}

public sealed class AgniOk<T, TError> : AgniResult<T, TError>, ISharedParts, IAgniDataMetadata<AgniOk<T, TError>>
{
    public AgniOk(T value)
    {
        Value = value;
    }

    public T Value { get; }

    object?[] ISharedParts.SharedParts() => [Value];
}

public sealed class AgniErr<T, TError> : AgniResult<T, TError>, ISharedParts, IAgniDataMetadata<AgniErr<T, TError>>
{
    public AgniErr(TError error)
    {
        Error = error;
    }

    public TError Error { get; }

    object?[] ISharedParts.SharedParts() => [Error];
}

public abstract class AgniResult<TError> : IAgniData
{
    private protected AgniResult()
    {
    }
}

public sealed class AgniOk<TError> : AgniResult<TError>, IAgniDataMetadata<AgniOk<TError>>
{
}

public sealed class AgniErr<TError> : AgniResult<TError>, ISharedParts, IAgniDataMetadata<AgniErr<TError>>
{
    public AgniErr(TError error)
    {
        Error = error;
    }

    public TError Error { get; }

    object?[] ISharedParts.SharedParts() => [Error];
}
