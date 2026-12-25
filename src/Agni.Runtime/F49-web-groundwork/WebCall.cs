using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

public abstract class WebCall
{
    public abstract object? Input(int parameter);

    public abstract void Give(object? answer);

    [DoesNotReturn]
    public static void NoRoute(long route) => throw new ArgumentOutOfRangeException(nameof(route), route, "The program has no route with this number.");
}
