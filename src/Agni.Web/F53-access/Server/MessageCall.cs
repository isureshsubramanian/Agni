using Agni.Runtime;

namespace Agni.Web.Access;

internal sealed class MessageCall(object?[] inputs) : WebCall
{
    private object? _answer;
    private int _given;

    public bool Given => Volatile.Read(ref _given) == 1;

    public object? Answer => Volatile.Read(ref _answer);

    public override object? Input(int parameter) => inputs[parameter];

    public override void Give(object? answer)
    {
        if (Interlocked.CompareExchange(ref _given, 1, 0) != 0)
        {
            throw new InvalidOperationException("A message is answered only once.");
        }

        Volatile.Write(ref _answer, answer);
    }
}
