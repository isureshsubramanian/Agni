using Agni.Core;

namespace Agni.Obligations;

internal static class Termination
{
    public static string? Open(CoreFunction function, ProgramFacts facts)
    {
        if (CoreWalk.Statements(function.Body).Any(static s => s is CoreLoop { Counter: null, Quantifier: null } loop
            && !loop.Promises.Any(static p => !p.IsInvariant)))
        {
            return Limits.MayNotFinish;
        }

        if (facts.CallsItself(function.Name))
        {
            if (facts.CallsItselfThroughOthers(function.Name))
            {
                return Limits.MayNotFinishOthers;
            }

            if (function.Decreases is null)
            {
                return Limits.MayNotFinishCalls;
            }
        }

        return CoreWalk.Expressions(function.Body).Any(static e => e is CorePrimitive { Operation: CoreOperation.CallValue })
            ? Limits.MayNotFinishValue
            : null;
    }

    public static bool IsTermination(ObligationKind kind) => kind is ObligationKind.DecreasesBounded or ObligationKind.DecreasesShrinks;
}
