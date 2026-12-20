namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? ApplyParallel(CorePrimitive primitive, object?[] a)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.TaskStart:
                var task = (CoreClosure)a[0]!;
                object? value = Invoke(task.Function, task.Captures is null ? [] : [task.Captures]);
                return new CoreStarted(value);
            case CoreOperation.DeepShare:
                return a[0];
            default:
                throw new NotSupportedException($"Unknown core operation {primitive.Operation}.");
        }
    }

    private static object? Waited(object? value) => value is CoreStarted started ? started.Value : value;

    private sealed record CoreStarted(object? Value);
}
