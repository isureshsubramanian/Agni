namespace Agni.Emit;

public sealed class Outcome<T>
    where T : class
{
    private readonly T? _value;

    private Outcome(T? value, IReadOnlyList<string> problems)
    {
        _value = value;
        Problems = problems;
    }

    public bool Succeeded => _value is not null;

    public IReadOnlyList<string> Problems { get; }

    public T Value => _value ?? throw new InvalidOperationException("There is no value: " + string.Join(" ", Problems));

    internal static Outcome<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new Outcome<T>(value, []);
    }

    internal static Outcome<T> Failure(string problem) => new(null, [problem]);
}

public static class Outcome
{
    public static Outcome<T> Ok<T>(T value)
        where T : class => Outcome<T>.Success(value);

    public static Outcome<T> Failed<T>(string problem)
        where T : class => Outcome<T>.Failure(problem);
}
