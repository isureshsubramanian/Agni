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

        if (facts.InInterfaceCircle(function.Name))
        {
            return Limits.MayNotFinishInterface;
        }

        if (facts.CallsItself(function.Name))
        {
            bool others = facts.CallsItselfThroughOthers(function.Name);
            if (function.Decreases is null && !facts.IsWalkedTask(function.Name))
            {
                return others ? ThroughOthers(function, facts) : Limits.MayNotFinishCalls;
            }

            if (others && MissesALine(function, facts))
            {
                return ThroughOthers(function, facts);
            }
        }

        return Untracked(function);
    }

    private static string ThroughOthers(CoreFunction function, ProgramFacts facts) =>
        facts.ThroughHelper(function.Name) is { } helper ? Limits.Finishing + helper : Limits.MayNotFinishOthers;

    public static bool MissesALine(CoreFunction function, ProgramFacts facts) =>
        facts.Circle(function.Name).Any(other => !facts.IsWalkedTask(other) && facts.Find(other) is not { Decreases: not null });

    public static string? Untracked(CoreFunction function)
    {
        if (CoreWalk.Expressions(function.Body).Any(static e => e is CorePrimitive { Operation: CoreOperation.CallValue }))
        {
            return Limits.MayNotFinishValue;
        }

        return CoreWalk.Statements(function.Body).Any(static s => s is CoreSequenceLoop)
            || CoreWalk.Expressions(function.Body).Any(static e => e is CorePrimitive { Operation: CoreOperation.SequenceToList })
            ? Limits.MayNotFinishSequence
            : null;
    }

    public static bool IsTermination(ObligationKind kind) => kind is ObligationKind.DecreasesBounded or ObligationKind.DecreasesShrinks;
}
