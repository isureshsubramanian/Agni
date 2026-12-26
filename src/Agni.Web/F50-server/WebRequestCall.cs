using Agni.Runtime;

namespace Agni.Web;

public sealed class WebRequestCall : WebCall
{
    private readonly object?[] _inputs;
    private object? _answer;
    private int _given;

    internal WebRequestCall(WebRoute route, object?[] inputs, PersonSession? person, ProgramKey? key, CancellationToken stopping)
    {
        Route = route;
        _inputs = inputs;
        Person = person;
        Key = key;
        Stopping = stopping;
    }

    public WebRoute Route { get; }

    public PersonSession? Person { get; }

    public ProgramKey? Key { get; }

    public CancellationToken Stopping { get; }

    public override WebCaller Caller => Person is { Number: { } number } ? WebCaller.Person(number, Person.Roles) : WebCaller.Nobody;

    internal bool Given => Volatile.Read(ref _given) == 1;

    internal object? Answer => Volatile.Read(ref _answer);

    public override object? Input(int parameter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(parameter);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(parameter, _inputs.Length);
        return _inputs[parameter];
    }

    public override void Give(object? answer)
    {
        if (Interlocked.CompareExchange(ref _given, 1, 0) != 0)
        {
            throw new InvalidOperationException("A request is answered only once.");
        }

        Volatile.Write(ref _answer, answer);
    }
}
