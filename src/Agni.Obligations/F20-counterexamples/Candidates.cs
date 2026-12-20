using System.Numerics;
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
        IReadOnlyList<string> texts = InputShapes.TextCodes(result.Obligation.Inputs);
        string problem = ModelFinder.NoValues;
        Candidate? best = null;
        int[] bestRanks = [];
        foreach (IReadOnlyList<Formula> literals in openCases)
        {
            CandidateSearch search = ModelFinder.Find(literals, names, floats);
            if (search.Found is { } candidate)
            {
                if (floats.Count == 0 && texts.Count == 0)
                {
                    return result with { Candidate = candidate };
                }

                int[] floatRanks = SearchValues.FloatRanks(candidate, floats);
                int[] ranks = [floatRanks.Sum(), .. floatRanks, TextLength(candidate, texts)];
                if (best is null || ranks.AsSpan().SequenceCompareTo(bestRanks) < 0)
                {
                    best = candidate;
                    bestRanks = ranks;
                }

                continue;
            }

            if (string.Equals(search.Reason, ModelFinder.TooMuchWork, StringComparison.Ordinal))
            {
                problem = search.Reason;
            }
        }

        return best is not null ? result with { Candidate = best } : result with { CandidateProblem = problem };
    }

    private static int TextLength(Candidate candidate, IReadOnlyList<string> texts)
    {
        BigInteger total = BigInteger.Zero;
        foreach (string code in texts)
        {
            if (candidate.Evaluate(Term.Apply(TextHeads.Length, [Term.Name(code)])) is { Sign: > 0 } length)
            {
                total += length;
            }
        }

        return total > int.MaxValue ? int.MaxValue : (int)total;
    }
}
