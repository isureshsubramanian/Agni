using Agni.Runtime;

namespace Agni.Web.Tests.Routes;

internal sealed class RouteCall(object?[] inputs) : WebCall
{
    public object? Answer { get; private set; }

    public int Given { get; private set; }

    public override object? Input(int parameter) => inputs[parameter];

    public override void Give(object? answer)
    {
        Answer = answer;
        Given++;
    }
}
