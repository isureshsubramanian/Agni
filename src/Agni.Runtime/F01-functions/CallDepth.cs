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

    public static void EnterSequence(string function, string file, int line, int column)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            StopSequence(function, file, line, column);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StopSequence(string function, string file, int line, int column) =>
        ProgramStop.Stop(StopKind.CallsTooDeep, new SourceLocation(file, line, column), function);
}
