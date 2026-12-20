using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

public static class BitSearch
{
    private static readonly AsyncLocal<bool> NoCases = new();

    public static bool Cases => !NoCases.Value;

    public static IDisposable WithoutCases()
    {
        bool before = NoCases.Value;
        NoCases.Value = true;
        return new Restore(() => NoCases.Value = before);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}

internal sealed partial class Refuter
{
    public const int MostCountValues = 64;

    public const int MostCaseNames = 3;

    public const long MostCases = 65_536;

    public const long PolyWorkLimit = 10_000_000;

    private const int MostBitTerms = 48;

    private long polyCharge;

    private readonly Dictionary<string, bool> casesTried = new(StringComparer.Ordinal);

    private bool? casesApply;

    private const int MostCaseFinds = 4;

    private readonly List<Dictionary<string, BigInteger>> caseFinds = [];

    private readonly List<IReadOnlyList<Formula>> pinned = [];

    public (int Step, Formula Goal)? Target { get; set; }

    private bool BitFacts(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        List<Term> terms = BitTerms(branch);
        if (terms.Count == 0)
        {
            return Cases(branch, queue);
        }

        if (!branch.Tried.Add("bits|" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture)))
        {
            return Cases(branch, queue);
        }

        var known = new Dictionary<string, Interval?>(StringComparer.Ordinal);
        Interval? Atom(Term term)
        {
            if (!known.TryGetValue(term.Text, out Interval? found))
            {
                found = Range(branch, term) is ({ } low, { } high) && low <= high ? new Interval(low, high) : null;
                known.Add(term.Text, found);
            }

            return found;
        }

        bool progress = false;
        foreach (Term term in terms)
        {
            progress |= Facts(branch, queue, term, Atom);
        }

        return progress || Cases(branch, queue);
    }

    private static List<Term> BitTerms(Branch branch)
    {
        var found = new Dictionary<string, Term>(StringComparer.Ordinal);
        foreach ((_, Formula fact) in branch.Literals.Concat(branch.Choices))
        {
            foreach (Term term in Logic.TermsOf(fact))
            {
                if (KnownBits.IsBitTerm(term))
                {
                    found.TryAdd(term.Text, term);
                }
            }
        }

        return [.. found.Values.OrderBy(static t => t.Text.Length).ThenBy(static t => t.Text, StringComparer.Ordinal).Take(MostBitTerms)];
    }

    private bool Facts(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term, Func<Term, Interval?> atom)
    {
        Term a = term.Args[0];
        Term b = term.Args[1];
        if (!Logic.SubTerms(term).Any(static t => t.Kind == TermKind.Name))
        {
            return Eval(branch, queue, term);
        }

        if (term.Head is KnownBits.Left or KnownBits.Right)
        {
            if (!b.IsNumber)
            {
                return Count(branch, queue, term, atom);
            }

            if (b.Value.Sign < 0 || b.Value > KnownBits.LastCount)
            {
                return false;
            }

            int k = (int)b.Value;
            return term.Head == KnownBits.Left ? Shift(branch, queue, a, k) : k >= 1 && Mask(branch, queue, a, k);
        }

        if (term.Head == KnownBits.And && b.IsNumber && KnownBits.Run(b.Value) is (int j, int k2))
        {
            if (j == 0 || k2 == KnownBits.MostWidth)
            {
                return Mask(branch, queue, a, j == 0 ? k2 : j);
            }

            bool any = Field(branch, queue, a, j, k2);
            any |= Mask(branch, queue, a, k2);
            return Mask(branch, queue, a, j) | any;
        }

        Interval? left = KnownBits.Of(a, atom);
        Interval? right = KnownBits.Of(b, atom);
        int? both = left is { NonNegative: true } l && right is { NonNegative: true } r ? KnownBits.Width(new Interval(BigInteger.Zero, BigInteger.Max(l.High, r.High))) : null;
        int? apart = right is { } small && !b.IsNumber ? KnownBits.Width(small) : null;
        bool progress = Request(branch, queue, "bits", a.Text + " " + b.Text + " " + Word(both ?? apart ?? KnownBits.MostWidth), BitsFact(a, b, both ?? apart ?? KnownBits.MostWidth));
        if (apart is int width && width <= KnownBits.LastCount)
        {
            if (both is not null && both != apart)
            {
                progress |= Request(branch, queue, "bits", a.Text + " " + b.Text + " " + Word(width), BitsFact(a, b, width));
            }

            progress |= Mask(branch, queue, a, width);
        }

        return progress;
    }

    private bool Mask(Branch branch, Queue<(int Step, Formula Fact)> queue, Term a, int k) =>
        Request(branch, queue, "mask", a.Text + " " + Word(k), MaskFact(a, k));

    private bool Field(Branch branch, Queue<(int Step, Formula Fact)> queue, Term a, int j, int k)
    {
        Formula fact = Formula.Equal(
            Bit(KnownBits.And, a, Term.Number(KnownBits.Power(k) - KnownBits.Power(j))),
            Term.Exact(TermKind.Subtract, Bit(KnownBits.And, a, Term.Number(KnownBits.Power(k) - 1)), Bit(KnownBits.And, a, Term.Number(KnownBits.Power(j) - 1))));
        return Request(branch, queue, "field", a.Text + " " + Word(j) + " " + Word(k), fact);
    }

    private bool Shift(Branch branch, Queue<(int Step, Formula Fact)> queue, Term a, int k)
    {
        Term shifted = Bit(KnownBits.Left, a, Term.Number(k));
        Formula window = Formula.And(
            Formula.AtMost(Term.Number(-KnownBits.Power(KnownBits.LastCount - k)), a),
            Formula.AtMost(a, Term.Number(KnownBits.Power(KnownBits.LastCount - k) - 1)));
        Formula fact = Formula.And(
            Formula.Implies(window, Formula.Equal(shifted, Term.Exact(TermKind.Multiply, Term.Number(KnownBits.Power(k)), a))),
            Formula.And(
                Formula.AtMost(Term.Number(long.MinValue), shifted),
                Formula.AtMost(shifted, Term.Number(long.MaxValue))));
        return Request(branch, queue, "shift", a.Text + " " + Word(k), fact);
    }

    private bool Eval(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term)
    {
        if (KnownBits.Value(term, new Dictionary<string, BigInteger>(StringComparer.Ordinal)) is not { } value
            || polyCharge + KnownBits.Nodes(term) > PolyWorkLimit)
        {
            return false;
        }

        Formula fact = Formula.Equal(term, Term.Number(value));
        if (branch.Seen.ContainsKey(fact.Text))
        {
            return false;
        }

        polyCharge += KnownBits.Nodes(term);
        queue.Enqueue((writer.Add("eval", term.Text, fact), fact));
        return true;
    }

    private bool Count(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term, Func<Term, Interval?> atom)
    {
        Term n = term.Args[1];
        if (KnownBits.Of(n, atom) is not { } range || range.Low.Sign < 0 || range.High > KnownBits.LastCount || range.High - range.Low + 1 > MostCountValues)
        {
            return false;
        }

        if (range.Low == range.High)
        {
            return Fixed(branch, queue, term, range.Low);
        }

        Formula values = Values(n, range);
        if (branch.Seen.ContainsKey(values.Text))
        {
            return false;
        }

        int mark = writer.Steps;
        if (ProveValues(branch, n, range, values) is not int step)
        {
            writer.Truncate(mark);
            return false;
        }

        queue.Enqueue((step, values));
        return true;
    }

    private bool Fixed(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term, BigInteger value)
    {
        Term n = term.Args[1];
        Term count = Term.Number(value);
        Formula same = Formula.Equal(term, Bit(term.Head, term.Args[0], count));
        Formula equal = Formula.Equal(n, count);
        if (branch.Seen.ContainsKey(same.Text))
        {
            return false;
        }

        int step;
        if (branch.Seen.TryGetValue(equal.Text, out int seen))
        {
            step = seen;
        }
        else if (Follows(branch, Formula.AtMost(n, count)) && Follows(branch, Formula.AtMost(count, n)))
        {
            step = DeriveEqual(branch, n, count);
        }
        else
        {
            return false;
        }

        int reflexive = writer.Add("refl", string.Empty, Formula.Equal(term, term));
        queue.Enqueue((writer.Add("subst", CertificateWriter.Ref(step) + " " + CertificateWriter.Ref(reflexive), same), same));
        return true;
    }

    private static Formula Values(Term n, Interval range)
    {
        Formula values = Formula.Equal(n, Term.Number(range.High));
        for (BigInteger v = range.High - 1; v >= range.Low; v--)
        {
            values = Formula.Or(Formula.Equal(n, Term.Number(v)), values);
        }

        return values;
    }

    private int? ProveValues(Branch branch, Term n, Interval range, Formula values)
    {
        int assumed = writer.Add("assume", string.Empty, Formula.Not(values));
        var known = Nearby(branch, [Formula.Equal(n, n)]);
        int current = assumed;
        Formula rest = values;
        for (BigInteger v = range.Low; v <= range.High; v++)
        {
            Term value = Term.Number(v);
            int denied = current;
            if (rest.Kind == FormulaKind.Or)
            {
                Formula both = Formula.And(Formula.Not(rest.A), Formula.Not(rest.B));
                int split = writer.Add("not-or", CertificateWriter.Ref(current), both);
                denied = writer.Add("and-elim", CertificateWriter.Ref(split), both.A);
                current = writer.Add("and-elim", CertificateWriter.Ref(split), both.B);
                rest = rest.B;
            }

            Formula below = Formula.Below(n, value);
            Formula above = Formula.Below(value, n);
            int sides = writer.Add("neq", CertificateWriter.Ref(denied), Formula.Or(below, above));
            int low = writer.Add("assume", string.Empty, below);
            if (new Elimination(writer, products).Refute(known.Append((low, below))) is not int contradiction)
            {
                return null;
            }

            int closed = writer.Add("close", CertificateWriter.Ref(low) + " " + CertificateWriter.Ref(contradiction), Formula.Not(below));
            known.Add((writer.Add("or-elim", CertificateWriter.Ref(sides) + " " + CertificateWriter.Ref(closed), above), above));
        }

        if (new Elimination(writer, products).Refute(known) is not int last)
        {
            return null;
        }

        Formula twice = Formula.Not(Formula.Not(values));
        int outer = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(last), twice);
        return writer.Add("notnot", CertificateWriter.Ref(outer), values);
    }

    private bool Cases(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        if (!BitSearch.Cases || SolverSpent || Target is not (int goalStep, Formula goal) || branch.Choices.Exists(c => !Settled(branch, c.Fact)))
        {
            return false;
        }

        casesApply ??= KnownBits.Evaluable(goal) && Logic.NamesOf(goal).Distinct(StringComparer.Ordinal).Count() is > 0 and <= MostCaseNames;
        if (casesApply != true || CaseRanges(branch, goal) is not { } found)
        {
            return TermCases(branch, queue, goalStep, goal);
        }

        string key = string.Join(";", found.Ranges.Select(static r => r.Name.Text + ":" + r.Low.ToString(CultureInfo.InvariantCulture) + ":" + r.High.ToString(CultureInfo.InvariantCulture)));
        if (!casesTried.TryGetValue(key, out bool holds))
        {
            writer.Spend(found.Combinations);
            ChargeSolver(found.Combinations * KnownBits.Nodes(goal));
            holds = HoldsEverywhere(goal, found.Ranges, found.Combinations, caseFinds);
            casesTried.Add(key, holds);
        }

        long charge = found.Combinations * KnownBits.Nodes(goal);
        if (!holds || polyCharge + charge > PolyWorkLimit)
        {
            return false;
        }

        int mark = writer.Steps;
        var refs = new List<int>();
        foreach ((Term x, BigInteger low, BigInteger high) in found.Ranges)
        {
            if (Limit(branch, Formula.AtMost(Term.Number(low), x)) is not int lowStep || Limit(branch, Formula.AtMost(x, Term.Number(high))) is not int highStep)
            {
                writer.Truncate(mark);
                return false;
            }

            refs.Add(lowStep);
            refs.Add(highStep);
        }

        polyCharge += charge;
        int shown = writer.Add("cases", string.Join(' ', refs.Select(CertificateWriter.Ref)), goal);
        queue.Enqueue((writer.Add("contra", CertificateWriter.Ref(shown) + " " + CertificateWriter.Ref(goalStep), Formula.False), Formula.False));
        return true;
    }

    private static bool Settled(Branch branch, Formula choice) =>
        branch.Seen.ContainsKey(choice.A.Text) || branch.Seen.ContainsKey(choice.B.Text);

    private (List<(Term Name, BigInteger Low, BigInteger High)> Ranges, long Combinations)? CaseRanges(Branch branch, Formula goal)
    {
        List<string> names = [.. Logic.NamesOf(goal).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var ranges = new List<(Term Name, BigInteger Low, BigInteger High)>();
        foreach (string name in names)
        {
            Term x = Term.Name(name);
            if (Range(branch, x) is not ({ } low, { } high) || low > high || high - low + 1 > MostCases)
            {
                return null;
            }

            ranges.Add((x, low, high));
        }

        long combinations = Combinations(ranges);
        if (combinations > MostCases || polyCharge + (combinations * KnownBits.Nodes(goal)) > PolyWorkLimit)
        {
            SplitReason ??= combinations > MostCases ? SolverReason.CaseSplitTooManyCases : SolverReason.CaseSplitOutOfSteps;
            return null;
        }

        return (ranges, combinations);
    }

    private static long Combinations(List<(Term Name, BigInteger Low, BigInteger High)> ranges)
    {
        BigInteger product = BigInteger.One;
        foreach ((_, BigInteger low, BigInteger high) in ranges)
        {
            product *= high - low + 1;
        }

        return product > MostCases ? MostCases + 1 : (long)product;
    }

    private void AddOpen(Branch branch)
    {
        List<Formula> literals = [.. branch.Literals.Select(static l => l.Fact)];
        foreach (Dictionary<string, BigInteger> find in caseFinds)
        {
            if (pinned.Count < MostOpenCases)
            {
                pinned.Add([.. literals, .. find.OrderBy(static v => v.Key, StringComparer.Ordinal).Select(static v => Formula.Equal(Term.Name(v.Key), Term.Number(v.Value)))]);
            }
        }

        if (open.Count < MostOpenCases)
        {
            open.Add(literals);
        }
    }

    private static BigInteger NearZero(BigInteger low, BigInteger high, long index)
    {
        if (low.Sign > 0)
        {
            return low + index;
        }

        if (high.Sign < 0)
        {
            return high - index;
        }

        BigInteger both = BigInteger.Min(-low, high);
        if (index <= both * 2)
        {
            BigInteger step = (index + 1) / 2;
            return index % 2 == 1 ? step : -step;
        }

        BigInteger beyond = both + index - (both * 2);
        return high > -low ? beyond : -beyond;
    }

    private static bool HoldsEverywhere(Formula goal, List<(Term Name, BigInteger Low, BigInteger High)> ranges, long combinations, List<Dictionary<string, BigInteger>> finds)
    {
        bool holds = true;
        var values = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        for (long n = 0; n < combinations; n++)
        {
            long rest = n;
            foreach ((Term x, BigInteger low, BigInteger high) in ranges)
            {
                long count = (long)(high - low + 1);
                values[x.Head] = NearZero(low, high, rest % count);
                rest /= count;
            }

            switch (KnownBits.Truth(goal, values))
            {
                case true:
                    continue;
                case false when finds.Count < MostCaseFinds:
                    holds = false;
                    finds.Add(new Dictionary<string, BigInteger>(values, StringComparer.Ordinal));
                    continue;
                default:
                    return false;
            }
        }

        return holds;
    }

    private bool Request(Branch branch, Queue<(int Step, Formula Fact)> queue, string rule, string arguments, Formula fact)
    {
        var chosen = new List<(string Path, Formula Leaf, bool Premise)>();
        Choose(branch, fact, string.Empty, chosen);
        if (chosen.Count == 0)
        {
            return false;
        }

        var steps = new Dictionary<string, (int Step, Formula Fact)>(StringComparer.Ordinal) { [string.Empty] = (writer.Add(rule, arguments, fact), fact) };
        foreach ((string path, Formula leaf, bool premise) in chosen)
        {
            int step = Reach(steps, path);
            if (!premise)
            {
                queue.Enqueue((step, leaf));
                continue;
            }

            int shown = Show(branch, leaf.A);
            queue.Enqueue((writer.Add("imp-elim", CertificateWriter.Ref(step) + " " + CertificateWriter.Ref(shown), leaf.B), leaf.B));
        }

        return true;
    }

    private void Choose(Branch branch, Formula fact, string path, List<(string Path, Formula Leaf, bool Premise)> chosen)
    {
        switch (fact.Kind)
        {
            case FormulaKind.And:
                Choose(branch, fact.A, path + "a", chosen);
                Choose(branch, fact.B, path + "b", chosen);
                break;
            case FormulaKind.Implies:
                if (!branch.Seen.ContainsKey(fact.B.Text) && Follows(branch, fact.A))
                {
                    chosen.Add((path, fact, true));
                }

                break;
            default:
                if (!branch.Seen.ContainsKey(fact.Text))
                {
                    chosen.Add((path, fact, false));
                }

                break;
        }
    }

    private int Reach(Dictionary<string, (int Step, Formula Fact)> steps, string path)
    {
        if (steps.TryGetValue(path, out (int Step, Formula Fact) known))
        {
            return known.Step;
        }

        string parent = path[..^1];
        int from = Reach(steps, parent);
        Formula whole = steps[parent].Fact;
        Formula part = path[^1] == 'a' ? whole.A : whole.B;
        int step = writer.Add("and-elim", CertificateWriter.Ref(from), part);
        steps.Add(path, (step, part));
        return step;
    }

    private bool Follows(Branch branch, Formula fact)
    {
        switch (fact.Kind)
        {
            case FormulaKind.And:
                return Follows(branch, fact.A) && Follows(branch, fact.B);
            case FormulaKind.Equal:
                return Contradicts(branch.Literals, Formula.Below(fact.Left, fact.Right)) && Contradicts(branch.Literals, Formula.Below(fact.Right, fact.Left));
            case FormulaKind.AtMost or FormulaKind.Below:
                Formula denial = Formula.Not(fact);
                return Contradicts(Nearby(branch, [denial]), denial);
            default:
                return false;
        }
    }

    private bool Contradicts(IEnumerable<(int Step, Formula Fact)> literals, Formula extra)
    {
        var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
        try
        {
            return new Elimination(scratch, products).Refute(literals.Append((0, extra))) is not null;
        }
        catch (OutOfBudget)
        {
            return false;
        }
        finally
        {
            writer.Spend(scratch.Work);
        }
    }

    private static Formula BitsFact(Term a, Term b, int k)
    {
        Term zero = Term.Number(BigInteger.Zero);
        Term power = Term.Number(KnownBits.Power(k));
        Term most = Term.Number(KnownBits.Power(k) - 1);
        Term and = Bit(KnownBits.And, a, b);
        Term or = Bit(KnownBits.Or, a, b);
        Term xor = Bit(KnownBits.Xor, a, b);
        Formula[] parts =
        [
            Formula.Equal(Term.Exact(TermKind.Add, a, b), Term.Exact(TermKind.Add, xor, Term.Exact(TermKind.Multiply, Term.Number(2), and))),
            Formula.Equal(or, Term.Exact(TermKind.Add, xor, and)),
            Formula.Implies(Formula.AtMost(zero, a), Formula.And(Formula.AtMost(zero, and), Formula.AtMost(and, a))),
            Formula.Implies(Formula.AtMost(zero, b), Formula.And(Formula.AtMost(zero, and), Formula.AtMost(and, b))),
            Formula.Implies(Formula.And(Formula.AtMost(zero, a), Formula.AtMost(zero, b)), Formula.AtMost(zero, xor)),
            Formula.Implies(Formula.And(Formula.Below(a, zero), Formula.Below(b, zero)), Formula.Below(and, zero)),
            Formula.Implies(
                Formula.And(Formula.AtMost(zero, a), Formula.And(Formula.Below(a, power), Formula.And(Formula.AtMost(zero, b), Formula.Below(b, power)))),
                Formula.And(Formula.Below(or, power), Formula.Below(xor, power))),
            Formula.Implies(
                Formula.And(Formula.Equal(Bit(KnownBits.And, a, most), zero), Formula.And(Formula.AtMost(zero, b), Formula.AtMost(b, most))),
                Formula.Equal(and, zero)),
        ];
        Formula result = parts[^1];
        for (int i = parts.Length - 2; i >= 0; i--)
        {
            result = Formula.And(parts[i], result);
        }

        return result;
    }

    private static Formula MaskFact(Term a, int k)
    {
        Term most = Term.Number(KnownBits.Power(k) - 1);
        Term low = Bit(KnownBits.And, a, most);
        Term split = Term.Exact(TermKind.Add, Term.Exact(TermKind.Multiply, Term.Number(KnownBits.Power(k)), Bit(KnownBits.Right, a, Term.Number(k))), low);
        return Formula.And(
            Formula.Equal(a, split),
            Formula.And(
                Formula.AtMost(Term.Number(BigInteger.Zero), low),
                Formula.And(
                    Formula.AtMost(low, most),
                    Formula.Equal(Bit(KnownBits.And, a, Term.Number(-KnownBits.Power(k))), Term.Exact(TermKind.Subtract, a, low)))));
    }

    private static Term Bit(string head, Term a, Term b) => Term.Apply(head, [a, b]);

    private static string Word(int value) => value.ToString(CultureInfo.InvariantCulture);
}
