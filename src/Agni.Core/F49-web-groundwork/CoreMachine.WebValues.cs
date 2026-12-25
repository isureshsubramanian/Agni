using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private static object ApplyWebValue(CoreOperation operation, object?[] a) => operation switch
    {
        CoreOperation.WebValueFits => WebValueChecks.Fits((string)a[0]!, (string)a[1]!),
        CoreOperation.WebNow => WebValueChecks.Now(),
        _ => SameSecret.Same((string)a[0]!, (string)a[1]!),
    };
}
