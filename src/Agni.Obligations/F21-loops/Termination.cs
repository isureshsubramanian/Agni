using Agni.Core;
using Agni.Diagnostics;

namespace Agni.Obligations;

public sealed record EndlessFunction(string Function, TextSpan Span, string Reason);

public static class Termination
{
    internal static string? Open(CoreFunction function, ProgramFacts facts)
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

    public static IReadOnlyList<EndlessFunction> MayNotFinish(CoreProgram program, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        program = ProofSteps.View(program);
        var facts = new ProgramFacts(program, cancellationToken);
        var found = new List<EndlessFunction>();
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (function.Library is not null || function.IsLemma || CoreWalk.IsPromiseHelper(function.Name) || CoreDataNames.IsHelper(function.Name)
                || !Verifier.IsNamedOrLifted(function.Name, only))
            {
                continue;
            }

            string? reason = Open(function, facts);
            if (reason is null or Limits.MayNotFinishValue or Limits.MayNotFinishSequence)
            {
                reason = function.Decreases is null && facts.ComesBackThroughValue(function.Name) ? Limits.MayComeBack : null;
            }

            if (reason is null && UnfinishedPackageCall(program, facts, function) is { } callee)
            {
                reason = Limits.PackageMayNotFinish(program.ShownName(callee));
            }

            string name = function.SpecializedFrom ?? function.Name;
            if (reason is not null && !found.Any(f => string.Equals(f.Function, name, StringComparison.Ordinal)))
            {
                found.Add(new EndlessFunction(name, function.NameSpan.Length > 0 ? function.NameSpan : function.Span,
                    reason.StartsWith(Limits.Finishing, StringComparison.Ordinal) ? reason[Limits.Finishing.Length..] : reason));
            }
        }

        return found;
    }

    private static string? UnfinishedPackageCall(CoreProgram program, ProgramFacts facts, CoreFunction function)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { function.Name };
        var pending = new Queue<CoreFunction>([function]);
        while (pending.TryDequeue(out CoreFunction? current))
        {
            foreach (CoreInterfaceCall call in CoreWalk.Expressions(current.Body.Concat(current.EntryChecks).Concat(current.SequenceEntryChecks)).OfType<CoreInterfaceCall>())
            {
                if (program.LibraryInterfaceMembers.TryGetValue((call.Interface, call.Member), out CoreLibraryFunction? member) && member.ProvedEnsures.Count == 0)
                {
                    return call.Interface + "." + call.Member;
                }
            }

            foreach (string name in facts.Needs(current).Where(seen.Add))
            {
                if (program.FindFunction(name) is not { } callee)
                {
                    continue;
                }

                if (callee.Library is { ProvedEnsures.Count: 0 })
                {
                    return name;
                }

                if (CoreWalk.IsPromiseHelper(name))
                {
                    pending.Enqueue(callee);
                }
            }
        }

        return null;
    }

    private static string ThroughOthers(CoreFunction function, ProgramFacts facts) =>
        facts.ThroughHelper(function.Name) is { } helper ? Limits.Finishing + helper : Limits.MayNotFinishOthers;

    internal static bool MissesALine(CoreFunction function, ProgramFacts facts) =>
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
