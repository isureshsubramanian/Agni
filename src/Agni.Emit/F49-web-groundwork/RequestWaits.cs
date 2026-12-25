using Agni.Core;

namespace Agni.Emit;

internal static class RequestWaits
{
    private const string WorkName = "Agni.Runtime.ContainedWork";

    private const string CancelName = "System.Threading.CancellationToken";

    public static MethodTarget ContinueMethod(ReferenceCatalog catalog) => Found(catalog.FindMethod(Found(catalog.FindType(WorkName)), "Continue", []));

    public static MethodTarget TokenMethod(ReferenceCatalog catalog) => Found(catalog.FindMethod(Found(catalog.FindType(WorkName)), "get_Token", []));

    public static MethodTarget UntilMethod(ReferenceCatalog catalog, ClrType result)
    {
        ClrType owner = Found(catalog.FindType(WorkName));
        return result.IsVoid
            ? Found(catalog.FindMethod(owner, "Until", [AsyncCode.TaskOf(catalog, result)]))
            : Found(catalog.FindGenericMethod(owner, "Until", [result], [AsyncCode.TaskOf(catalog, ClrType.MethodParameter(0))]));
    }

    public static (MethodTarget Method, CoreWait Wait)? CancelOverload(ReferenceCatalog catalog, MethodTarget method, CoreWait wait)
    {
        ClrType cancel = Found(catalog.FindType(CancelName));
        ClrType result = method.ReturnType.Kind == ClrTypeKind.GenericInstance ? method.ReturnType.Arguments[0] : ClrType.Void;
        foreach (CoreWait other in new[] { wait, wait == CoreWait.Task ? CoreWait.ValueTask : CoreWait.Task })
        {
            if (catalog.FindCancelOverload(method, cancel, AsyncCode.WaitTypeOf(catalog, other, result)) is { } found)
            {
                return (found, other);
            }
        }

        return null;
    }

    private static T Found<T>(Outcome<T> outcome) where T : class =>
        outcome.Succeeded ? outcome.Value : throw new InvalidOperationException(string.Join(" ", outcome.Problems));
}
