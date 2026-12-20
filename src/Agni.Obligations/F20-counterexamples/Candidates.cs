using System.Numerics;
using Agni.Prover;

namespace Agni.Obligations;

public static class Candidates
{
    public static ObligationResult Pick(ObligationResult result, IReadOnlyList<IReadOnlyList<Formula>> openCases)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(openCases);
        IReadOnlyList<string> plainNames = InputShapes.Names(result.Obligation.Inputs);
        IReadOnlyList<string> plainFloats = InputShapes.FloatNames(result.Obligation.Inputs);
        IReadOnlyList<string> texts = InputShapes.TextCodes(result.Obligation.Inputs);
        string problem = ModelFinder.NoValues;
        Candidate? best = null;
        int[] bestRanks = [];
        Dictionary<string, bool> lists = InputShapes.ListNames(result.Obligation.Inputs);
        IReadOnlyList<string> floats = plainFloats;
        foreach (IReadOnlyList<Formula> literals in openCases)
        {
            IReadOnlyList<string> names = plainNames;
            if (lists.Count > 0)
            {
                (string Atom, bool Decimal)[] atoms = [.. ListAtoms(literals, lists)];
                names = [.. plainNames, .. atoms.Where(static a => !a.Decimal).Select(static a => a.Atom)];
                floats = [.. plainFloats, .. atoms.Where(static a => a.Decimal).Select(static a => a.Atom)];
            }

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

    private static IEnumerable<(string Atom, bool Decimal)> ListAtoms(IReadOnlyList<Formula> literals, Dictionary<string, bool> lists)
    {
        Term[] applied = [.. literals.SelectMany(Logic.TermsOf).SelectMany(Logic.SubTerms)
            .Where(t => t.Kind == TermKind.Apply && t.Args.Count > 0 && t.Args[0].Kind == TermKind.Name && lists.ContainsKey(t.Args[0].Text))];
        return applied.Where(static t => t.Head == Walker.LengthName).Select(static t => (t.Text, false))
            .Concat(applied.Where(static t => t.Head == Walker.ItemName).Select(t => (t.Text, lists[t.Args[0].Text])))
            .Distinct();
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
