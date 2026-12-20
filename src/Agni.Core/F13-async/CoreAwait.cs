using System.Text;
using Agni.Diagnostics;

namespace Agni.Core;

public enum CoreWait
{
    None,

    Task,

    ValueTask,
}

public sealed record CoreAwait(CoreExpression Call, TextSpan Span) : CoreExpression(Waited(Call), Span)
{
    public bool WaitsForStarted => Call.Type.Kind == CoreTypeKind.Started;

    private static CoreType Waited(CoreExpression call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Type.Kind == CoreTypeKind.Started ? call.Type.Arguments[0] : call.Type;
    }
}

public static partial class CorePrinter
{
    private static bool AwaitExpression(StringBuilder text, CoreExpression expression)
    {
        if (expression is not CoreAwait awaited)
        {
            return false;
        }

        text.Append("(await ");
        Expression(text, awaited.Call);
        text.Append(')');
        return true;
    }
}
