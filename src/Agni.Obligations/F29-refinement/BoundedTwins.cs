using System.Globalization;
using Agni.Core;

namespace Agni.Obligations;

internal static class BoundedTwins
{
    internal static bool SplitsLists(CoreProgram program, ProgramFacts facts, CoreFunction function, int bound) =>
        bound <= WrittenLists.MostItems && TwinPromises.SimpleOf(program, function) is { } simple
        && facts.IsSteady(function.Name) && facts.IsSteady(simple.Name)
        && function.TypeParameters.Count == 0
        && function.Parameters.Count(static p => p.Type.Kind == CoreTypeKind.List) == 1
        && function.Parameters.Any(static p => p.Type is { Kind: CoreTypeKind.List, Arguments: [{ Kind: CoreTypeKind.IntType or CoreTypeKind.Byte }] })
        && CoreWalk.Statements(function.Body).Any(static s => s is CoreLoop)
        && CoreWalk.Statements(simple.Body).Any(static s => s is CoreLoop)
        && CallsAreProperties(function) && CallsAreProperties(simple);

    private static bool CallsAreProperties(CoreFunction function) =>
        CoreWalk.Expressions(function.Body).OfType<CoreCall>()
            .All(static call => CoreNamedProperties.PropertyOf(call.Function) is not null || CoreWalk.IsPromiseHelper(call.Function));

    internal static IReadOnlyList<Obligation> Walk(CoreProgram program, ProgramFacts facts, CoreFunction function,
        int bound, CancellationToken cancellationToken)
    {
        var goals = new List<Obligation>();
        for (int count = 0; count <= bound; count++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tally = new BoundedTally();
            var walker = new Walker(program, facts, function) { Mode = new WalkMode { Bound = bound, TwinListLength = count, Tally = tally, Nested = true } };
            if (!walker.Walk() || tally.RecursionCut || !walker.Found.Any(static o => o.Kind == ObligationKind.Twin)
                || goals.Count(static o => !o.ComesLast) + walker.Counted > ObligationGenerator.MaxObligations)
            {
                return [];
            }

            string helper = function.Name + "$twin";
            goals.AddRange(walker.Found.Where(static o => o.Kind != ObligationKind.ProofStep && o.Proof is null)
                .Select(o => o with
                {
                    Helper = helper,
                    Kind = ObligationKind.Twin,
                    Operation = null,
                    Check = null,
                    Inputs = walker.Inputs,
                    TwinListBound = bound,
                }));
        }

        return goals;
    }

    internal static string Describe(int bound) =>
        "both versions agree for explored returns with lists of length up to " + bound.ToString(CultureInfo.InvariantCulture);
}
