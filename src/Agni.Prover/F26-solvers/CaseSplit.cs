using System.Globalization;
using System.Numerics;
using Agni.Kernel;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    public const int MostBranchUnknowns = 3;

    public const int MostBranchDepth = 4;

    public const int MostBranchTrials = 96;

    private const long BranchTrialWork = 20_000;

    private const int MostSplitTerms = 12;

    private readonly Dictionary<string, bool> termCasesTried = new(StringComparer.Ordinal);

    private bool branchingOff;

    private int branchTrials;

    private bool branchLimit;

    private int? Branching(Branch branch)
    {
        if (Algebra is null || trial || branchingOff || SolverSpent || !Worth(branch))
        {
            return null;
        }

        int mark = writer.Steps;
        long before = writer.Work;
        branchTrials = 0;
        int? found = null;
        try
        {
            found = BranchSearch(branch, [], [], MostBranchDepth);
        }
        catch (OutOfBudget)
        {
            if (SplitReason is null or SolverReason.ResidueNoProof)
            {
                SplitReason = SolverReason.BranchOutOfSteps;
            }
            if (writer.Remaining <= 0)
            {
                throw;
            }
        }

        ChargeSolver(Math.Max(writer.Work - before, 0));
        if (found is int step && writer.Text().Length <= ProofKernel.MaxCertificateChars)
        {
            return step;
        }

        writer.Truncate(mark);
        if (branchLimit)
        {
            if (SplitReason is null or SolverReason.ResidueNoProof)
            {
                SplitReason = SolverReason.BranchOutOfSteps;
            }
        }
        else if (found is not null)
        {
            SplitReason ??= SolverReason.CertificateTooLarge;
        }

        branchingOff = true;
        return null;
    }

    private int? BranchSearch(Branch branch, List<(int Step, Formula Fact)> sides, List<string> used, int depth)
    {
        if (depth == 0)
        {
            branchLimit = true;
            return null;
        }

        foreach ((Term variable, BigInteger cut) in BranchCandidates(branch, sides, used))
        {
            if (branchTrials >= MostBranchTrials || SolverSpent)
            {
                branchLimit = true;
                return null;
            }

            int mark = writer.Steps;
            List<string> chosen = used.Contains(variable.Text, StringComparer.Ordinal) ? used : [.. used, variable.Text];
            Formula below = Formula.AtMost(variable, Term.Number(cut));
            int assumed = writer.Add("assume", string.Empty, below);
            List<(int Step, Formula Fact)> lowSides = [.. sides, (assumed, below)];
            if ((BranchTrial(branch, lowSides) ?? BranchSearch(branch, lowSides, chosen, depth - 1)) is not int lowFalse)
            {
                writer.Truncate(mark);
                continue;
            }

            Formula above = Formula.Not(below);
            int closed = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(lowFalse), above);
            List<(int Step, Formula Fact)> highSides = [.. sides, (closed, above)];
            if ((BranchTrial(branch, highSides) ?? BranchSearch(branch, highSides, chosen, depth - 1)) is int highFalse)
            {
                return highFalse;
            }

            writer.Truncate(mark);
        }

        return null;
    }

    private int? BranchTrial(Branch branch, List<(int Step, Formula Fact)> sides)
    {
        if (branchTrials >= MostBranchTrials || SolverSpent)
        {
            branchLimit = true;
            return null;
        }

        branchTrials++;
        long before = writer.Work;
        CertificateWriter fork = writer.Fork(Math.Clamp(writer.Remaining / 4, 0, BranchTrialWork));
        var inner = new Refuter(fork, this);
        try
        {
            if (inner.Refute(branch.Copy(), sides) is int found)
            {
                writer.Adopt(fork);
                witnesses = inner.witnesses;
                products.UnionWith(inner.products);
                return found;
            }
        }
        catch (OutOfBudget)
        {
            branchLimit = true;
        }

        writer.Spend(Math.Min(Math.Max(fork.Work - before, 0), Math.Max(writer.Remaining - 1, 0)));
        return null;
    }

    private List<(Term Variable, BigInteger Cut)> BranchCandidates(Branch branch, List<(int Step, Formula Fact)> sides, List<string> used)
    {
        var names = new SortedDictionary<string, Term>(StringComparer.Ordinal);
        foreach (Term term in branch.Literals.SelectMany(static l => Logic.TermsOf(l.Fact)).Where(Logic.IsProduct))
        {
            foreach (Term name in Logic.SubTerms(term).Where(static t => t.Kind == TermKind.Name))
            {
                names.TryAdd(name.Text, name);
            }
        }

        List<(int Step, Formula Fact)> known = [.. branch.Literals, .. sides];
        var found = new List<(Term Variable, BigInteger Cut, int Bounds)>();
        foreach (Term name in names.Values)
        {
            if (used.Count >= MostBranchUnknowns && !used.Contains(name.Text, StringComparer.Ordinal))
            {
                continue;
            }

            var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
            (BigInteger? low, BigInteger? high) = (null, null);
            try
            {
                (low, high) = new Elimination(scratch, polynomial: true).Range(known, name);
            }
            catch (OutOfBudget)
            {
            }
            finally
            {
                writer.Spend(scratch.Work);
            }

            if (low is { } l && high is { } h && l >= h)
            {
                continue;
            }

            BigInteger cut = BigInteger.Zero;
            if (low is { } least && least > cut)
            {
                cut = least;
            }

            if (high is { } most && most - 1 < cut)
            {
                cut = most - 1;
            }

            found.Add((name, cut, (low is null ? 0 : 1) + (high is null ? 0 : 1)));
        }

        return [.. found.OrderBy(static f => f.Bounds).Select(static f => (f.Variable, f.Cut))];
    }

    private bool TermCases(Branch branch, Queue<(int Step, Formula Fact)> queue, int goalStep, Formula goal)
    {
        if (!branch.Tried.Add("term-cases|" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture)))
        {
            return false;
        }

        List<Term> candidates = [.. Logic.TermsOf(goal)
            .Where(static t => t.Kind is not (TermKind.Name or TermKind.Number) && KnownBits.Evaluable(t) && Logic.SubTerms(t).Any(static s => s.Kind == TermKind.Name))
            .DistinctBy(static t => t.Text)
            .OrderByDescending(KnownBits.Nodes)
            .ThenBy(static t => t.Text, StringComparer.Ordinal)
            .Take(MostSplitTerms)];
        if (candidates.Count == 0)
        {
            return false;
        }

        var ranges = new Dictionary<string, (BigInteger Low, BigInteger High)?>(StringComparer.Ordinal);
        foreach (List<Term> chosen in TermSets(candidates))
        {
            List<string> fresh = FreshNames(chosen.Count);
            Formula abstracted = goal;
            for (int i = 0; i < chosen.Count; i++)
            {
                abstracted = Abstract(abstracted, chosen[i], Term.Name(fresh[i]));
            }

            var left = new HashSet<string>(Logic.NamesOf(abstracted), StringComparer.Ordinal);
            if (!KnownBits.Evaluable(abstracted) || left.Count != fresh.Count || !fresh.TrueForAll(left.Contains))
            {
                continue;
            }

            var found = new List<(Term Name, BigInteger Low, BigInteger High)>();
            for (int i = 0; i < chosen.Count; i++)
            {
                if (!ranges.TryGetValue(chosen[i].Text, out (BigInteger Low, BigInteger High)? range))
                {
                    range = Range(branch, chosen[i]) is ({ } low, { } high) && low <= high && high - low < MostCases ? (low, high) : null;
                    ranges.Add(chosen[i].Text, range);
                }

                if (range is not { } known)
                {
                    break;
                }

                found.Add((Term.Name(fresh[i]), known.Low, known.High));
            }

            if (found.Count != chosen.Count)
            {
                continue;
            }

            long combinations = Combinations(found);
            long charge = combinations * KnownBits.Nodes(abstracted);
            if (combinations > MostCases || polyCharge + charge > PolyWorkLimit)
            {
                SplitReason ??= combinations > MostCases ? SolverReason.CaseSplitTooManyCases : SolverReason.CaseSplitOutOfSteps;
                continue;
            }

            string key = abstracted.Text + "|" + string.Join(";", found.Select(static r => r.Low.ToString(CultureInfo.InvariantCulture) + ":" + r.High.ToString(CultureInfo.InvariantCulture)));
            if (!termCasesTried.TryGetValue(key, out bool holds))
            {
                writer.Spend(combinations);
                ChargeSolver(charge);
                holds = HoldsEverywhere(abstracted, found, combinations, []);
                termCasesTried.Add(key, holds);
            }

            if (holds && EmitTermCases(branch, queue, goalStep, chosen, found, abstracted, charge))
            {
                return true;
            }
        }

        return false;
    }

    private bool EmitTermCases(Branch branch, Queue<(int Step, Formula Fact)> queue, int goalStep, List<Term> chosen, List<(Term Name, BigInteger Low, BigInteger High)> found, Formula abstracted, long charge)
    {
        int mark = writer.Steps;
        var limits = new List<(int Step, Formula Fact)>();
        for (int i = 0; i < chosen.Count; i++)
        {
            Formula lowFact = Formula.AtMost(Term.Number(found[i].Low), chosen[i]);
            Formula highFact = Formula.AtMost(chosen[i], Term.Number(found[i].High));
            if (Limit(branch, lowFact) is not int lowStep || Limit(branch, highFact) is not int highStep)
            {
                writer.Truncate(mark);
                return false;
            }

            limits.Add((lowStep, lowFact));
            limits.Add((highStep, highFact));
        }

        Formula body = Formula.Not(abstracted);
        for (int i = found.Count - 1; i >= 0; i--)
        {
            body = Formula.And(Formula.AtMost(Term.Number(found[i].Low), found[i].Name), Formula.And(Formula.AtMost(found[i].Name, Term.Number(found[i].High)), body));
        }

        Formula claim = body;
        for (int i = found.Count - 1; i >= 0; i--)
        {
            claim = Formula.Exists(found[i].Name.Head, claim);
        }

        foreach ((Term bound, _, _) in found)
        {
            taken.Add(bound.Head);
        }

        int assumed = writer.Add("assume", string.Empty, claim);
        int current = assumed;
        Formula open = claim;
        var witnessNames = new List<string>();
        for (int i = 0; i < found.Count; i++)
        {
            string name = FreshNames(1)[0];
            taken.Add(name);
            witnessNames.Add(name);
            open = Substitution.Replace(open.A, open.Head, Term.Name(name));
            current = writer.Add("witness", CertificateWriter.Ref(current) + " " + name, open);
        }

        var bounds = new List<int>();
        for (int i = 0; i < found.Count; i++)
        {
            bounds.Add(writer.Add("and-elim", CertificateWriter.Ref(current), open.A));
            int rest = writer.Add("and-elim", CertificateWriter.Ref(current), open.B);
            bounds.Add(writer.Add("and-elim", CertificateWriter.Ref(rest), open.B.A));
            current = writer.Add("and-elim", CertificateWriter.Ref(rest), open.B.B);
            open = open.B.B;
        }

        Formula instance = abstracted;
        for (int i = 0; i < found.Count; i++)
        {
            instance = Substitution.Replace(instance, found[i].Name.Head, Term.Name(witnessNames[i]));
        }

        polyCharge += charge;
        int shown = writer.Add("cases", string.Join(' ', bounds.Select(CertificateWriter.Ref)), instance);
        int clash = writer.Add("contra", CertificateWriter.Ref(shown) + " " + CertificateWriter.Ref(current), Formula.False);
        Formula denied = Formula.Not(claim);
        int step = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(clash), denied);
        Formula fact = denied;
        for (int i = 0; i < chosen.Count; i++)
        {
            Formula inner = fact.A;
            Formula universal = Formula.Forall(inner.Head, Formula.Not(inner.A));
            int general = writer.Add("not-exists", CertificateWriter.Ref(step), universal);
            fact = Substitution.Replace(universal.A, universal.Head, chosen[i]);
            step = writer.Add("inst", CertificateWriter.Ref(general) + " " + chosen[i].Text, fact);
        }

        foreach ((int limitStep, Formula limitFact) in limits)
        {
            queue.Enqueue((limitStep, limitFact));
        }

        queue.Enqueue((step, fact));
        return true;
    }

    private List<string> FreshNames(int count)
    {
        var names = new List<string>();
        int index = 0;
        while (names.Count < count)
        {
            index++;
            string name = "R" + index.ToString(CultureInfo.InvariantCulture);
            if (!taken.Contains(name))
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static IEnumerable<List<Term>> TermSets(List<Term> candidates)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            yield return [candidates[i]];
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            for (int j = i + 1; j < candidates.Count; j++)
            {
                yield return [candidates[i], candidates[j]];
            }
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            for (int j = i + 1; j < candidates.Count; j++)
            {
                for (int k = j + 1; k < candidates.Count; k++)
                {
                    yield return [candidates[i], candidates[j], candidates[k]];
                }
            }
        }
    }

    private static Formula Abstract(Formula formula, Term target, Term name) => formula.Kind switch
    {
        FormulaKind.Not => Formula.Not(Abstract(formula.A, target, name)),
        FormulaKind.And => Formula.And(Abstract(formula.A, target, name), Abstract(formula.B, target, name)),
        FormulaKind.Or => Formula.Or(Abstract(formula.A, target, name), Abstract(formula.B, target, name)),
        FormulaKind.Implies => Formula.Implies(Abstract(formula.A, target, name), Abstract(formula.B, target, name)),
        FormulaKind.Equal => Formula.Equal(Abstract(formula.Left, target, name), Abstract(formula.Right, target, name)),
        FormulaKind.AtMost => Formula.AtMost(Abstract(formula.Left, target, name), Abstract(formula.Right, target, name)),
        FormulaKind.Below => Formula.Below(Abstract(formula.Left, target, name), Abstract(formula.Right, target, name)),
        _ => formula,
    };

    private static Term Abstract(Term term, Term target, Term name)
    {
        if (string.Equals(term.Text, target.Text, StringComparison.Ordinal))
        {
            return name;
        }

        return term.Kind switch
        {
            TermKind.Number or TermKind.Name => term,
            TermKind.Apply => Term.Apply(term.Head, [.. term.Args.Select(a => Abstract(a, target, name))]),
            _ => Term.Exact(term.Kind, Abstract(term.Args[0], target, name), Abstract(term.Args[1], target, name)),
        };
    }
}
