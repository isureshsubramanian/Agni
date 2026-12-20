using Agni.Prover;

namespace Agni.Obligations;

public static class Candidates
{
    public static ObligationResult Pick(ObligationResult result, IReadOnlyList<IReadOnlyList<Formula>> openCases)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(openCases);
        IReadOnlyList<string> names = InputShapes.Names(result.Obligation.Inputs);
        IReadOnlyList<string> floats = InputShapes.FloatNames(result.Obligation.Inputs);
        string problem = ModelFinder.NoValues;
        foreach (IReadOnlyList<Formula> literals in openCases)
        {
            CandidateSearch search = ModelFinder.Find(literals, names, floats);
            if (search.Found is { } candidate)
            {
                return result with { Candidate = candidate };
            }

            if (string.Equals(search.Reason, ModelFinder.TooMuchWork, StringComparison.Ordinal))
            {
                problem = search.Reason;
            }
        }

        return result with { CandidateProblem = problem };
    }
}
