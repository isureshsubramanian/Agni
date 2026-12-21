using System.Runtime.CompilerServices;

namespace Agni.Runtime;

public static class CallDepth
{
    public static void Enter(string function, SourceLocation location)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            ProgramStop.Stop(StopKind.CallsTooDeep, location, function);
        }
    }
}
