using System.Globalization;
using System.Numerics;
using Agni.Kernel;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private bool residuesOff;

    private int? Residues(Branch branch)
    {
        if (Algebra is null || trial || residuesOff || SolverSpent || !ResidueSplit.Worth(branch.Literals))
        {
            return null;
        }

        long allowance = Math.Min(writer.Remaining / 2, Account?.RemainingGoal ?? long.MaxValue);
        if (allowance <= 0)
        {
            SplitReason = SolverReason.ResidueOutOfSteps;
            return null;
        }

        long before = writer.Work;
        CertificateWriter fork = writer.Fork(allowance);
        var split = new ResidueSplit(fork, branch.Seen);
        int? found = null;
        string? reason = null;
        try
        {
            found = split.Refute(branch.Literals);
        }
        catch (OutOfBudget)
        {
            reason = SolverReason.ResidueOutOfSteps;
        }

        long used = Math.Max(fork.Work - before, 0);
        ChargeSolver(Math.Min(used, allowance));
        if (found is int step && fork.Text().Length <= ProofKernel.MaxCertificateChars)
        {
            writer.Adopt(fork);
            return step;
        }

        SplitReason = found is not null
            ? SolverReason.CertificateTooLarge
            : split.Reason ?? reason ?? SplitReason ?? SolverReason.ResidueNoProof;

        residuesOff = true;
        writer.Spend(Math.Min(used, Math.Max(writer.Remaining - 1, 0)));
        return null;
    }
}

internal sealed class ResidueSplit
{
    public const int MostNames = 3;

    private readonly CertificateWriter writer;

    private readonly IReadOnlyDictionary<string, int> seen;

    private readonly Dictionary<string, Term> monomials = new(StringComparer.Ordinal);

    private readonly List<(int Step, Formula Fact)> pool = [];

    private readonly List<Level> levels = [];

    private long cases;

    public string? Reason { get; private set; }

    public ResidueSplit(CertificateWriter writer, IReadOnlyDictionary<string, int> seen)
    {
        this.writer = writer;
        this.seen = seen;
    }

    public static bool Worth(IEnumerable<(int Step, Formula Fact)> literals)
    {
        ArgumentNullException.ThrowIfNull(literals);
        var scratch = new Dictionary<string, Term>(StringComparer.Ordinal);
        var bases = new Dictionary<string, (Term Name, BigInteger Modulus)>(StringComparer.Ordinal);
        foreach ((_, Formula fact) in literals)
        {
            if (Logic.TermsOf(fact).Any(static t => IsDivision(t)))
            {
                return true;
            }

            AddEqualityBases(fact, scratch, bases);
            if (bases.Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    public int? Refute(IReadOnlyList<(int Step, Formula Fact)> literals)
    {
        pool.AddRange(literals);
        var divisions = new Dictionary<string, (Term Dividend, BigInteger Divisor)>(StringComparer.Ordinal);
        var bases = new Dictionary<string, (Term Name, BigInteger Modulus)>(StringComparer.Ordinal);
        foreach ((_, Formula fact) in literals)
        {
            foreach (Term term in Logic.TermsOf(fact))
            {
                if (IsDivision(term))
                {
                    divisions.TryAdd(Key(term.Args[0], term.Args[1].Value), (term.Args[0], term.Args[1].Value));
                }
            }

            AddEqualityBases(fact, monomials, bases);
        }

        foreach ((Term dividend, BigInteger divisor) in divisions.Values)
        {
            foreach (Term name in Logic.SubTerms(dividend).Where(static t => t.Kind == TermKind.Name).DistinctBy(static t => t.Text))
            {
                AddBase(bases, name, Smallest(dividend, name, divisor));
            }
        }

        foreach (string single in bases.Where(static b => b.Value.Modulus < 2).Select(static b => b.Key).ToList())
        {
            bases.Remove(single);
        }

        if (bases.Count == 0)
        {
            return null;
        }

        if (bases.Count > MostNames)
        {
            Reason = SolverReason.ResidueTooManyCases;
            return null;
        }

        BigInteger combinations = BigInteger.One;
        foreach ((Term name, BigInteger modulus) in bases.Values.OrderBy(static b => b.Name.Text, StringComparer.Ordinal))
        {
            combinations *= (2 * modulus) - 1;
            divisions.TryAdd(Key(name, modulus), (name, modulus));
        }

        if (combinations > ProofKernel.MaxCases)
        {
            Reason = SolverReason.ResidueTooManyCases;
            return null;
        }

        var known = new Dictionary<string, Division>(StringComparer.Ordinal);
        foreach ((string key, (Term dividend, BigInteger divisor)) in divisions)
        {
            known.Add(key, Ensure(dividend, divisor));
        }

        foreach ((Term name, BigInteger modulus) in bases.Values.OrderBy(static b => b.Name.Text, StringComparer.Ordinal))
        {
            Formula square = Formula.AtMost(Term.Number(BigInteger.Zero), Term.Exact(TermKind.Multiply, name, name));
            pool.Add((writer.Add("sq", name.Text, square), square));
            levels.Add(NewLevel(known[Key(name, modulus)], name));
        }

        var baseAtoms = new HashSet<string>(levels.Select(static l => l.Atom.Text), StringComparer.Ordinal);
        var others = new List<Level>();
        foreach (Division division in known.Values)
        {
            if (!baseAtoms.Contains(division.Remainder.Text) && others.TrueForAll(l => !string.Equals(l.Atom.Text, division.Remainder.Text, StringComparison.Ordinal)))
            {
                others.Add(NewLevel(division, null));
            }
        }

        levels.AddRange(others.OrderBy(static l => l.High - l.Low).ThenBy(static l => l.Atom.Text, StringComparer.Ordinal));
        BigInteger walked = BigInteger.One;
        foreach (Level level in levels.Where(static l => l.Name is not null))
        {
            walked *= level.High - level.Low + 1;
        }

        if (walked > ProofKernel.MaxCases)
        {
            Reason = SolverReason.ResidueTooManyCases;
            return null;
        }

        return Walk(0, []);
    }

    private BigInteger Smallest(Term dividend, Term name, BigInteger divisor)
    {
        if (PolyForm.Of(dividend, monomials) is not { } form)
        {
            return divisor;
        }

        Term probe = Term.Name("residue#probe");
        monomials.TryAdd(probe.Text, probe);
        for (BigInteger modulus = BigInteger.One; modulus < divisor; modulus++)
        {
            if (!(divisor % modulus).IsZero)
            {
                continue;
            }

            bool fits = true;
            for (BigInteger value = 1 - modulus; value < modulus && fits; value++)
            {
                var shifted = new LinearForm { Constant = value };
                shifted.Coefficients.Add(probe.Text, modulus);
                fits = SubstituteOne(form, name.Text, shifted) is { } done
                    && done.Result.Coefficients.All(c => (c.Value % divisor).IsZero || !PolyForm.AtomsOf(c.Key).Contains(probe.Text, StringComparer.Ordinal));
            }

            if (fits)
            {
                return modulus;
            }
        }

        return divisor;
    }

    private static bool IsDivision(Term term) =>
        term.Kind is TermKind.Divide or TermKind.Remainder && term.Args[1].IsNumber && term.Args[1].Value >= 2;

    private static string Key(Term dividend, BigInteger divisor) =>
        dividend.Text + " " + divisor.ToString(CultureInfo.InvariantCulture);

    private static void AddBase(Dictionary<string, (Term Name, BigInteger Modulus)> bases, Term name, BigInteger modulus)
    {
        BigInteger current = bases.TryGetValue(name.Text, out (Term Name, BigInteger Modulus) found) ? found.Modulus : BigInteger.One;
        bases[name.Text] = (name, current / BigInteger.GreatestCommonDivisor(current, modulus) * modulus);
    }

    private static void AddEqualityBases(Formula fact, Dictionary<string, Term> monomials, Dictionary<string, (Term Name, BigInteger Modulus)> bases)
    {
        if (fact.Kind != FormulaKind.Equal || !Logic.TermsOf(fact).Any(Logic.IsProduct) || PolyForm.Literal(fact, monomials) is not { } literal)
        {
            return;
        }

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string key in literal.Form.Coefficients.Keys.Where(static k => PolyForm.Degree(k) >= 2))
        {
            names.UnionWith(PolyForm.AtomsOf(key).Where(a => monomials[a].Kind == TermKind.Name));
        }

        foreach (string name in names)
        {
            BigInteger divisor = BigInteger.Zero;
            foreach ((string key, BigInteger coefficient) in literal.Form.Coefficients)
            {
                if (!PolyForm.AtomsOf(key).Contains(name, StringComparer.Ordinal))
                {
                    divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
                }
            }

            if (divisor >= 2)
            {
                AddBase(bases, monomials[name], divisor);
            }
        }
    }

    private Division Ensure(Term dividend, BigInteger divisor)
    {
        Term k = Term.Number(divisor);
        Term quotient = Term.Exact(TermKind.Divide, dividend, k);
        Term remainder = Term.Exact(TermKind.Remainder, dividend, k);
        Formula equal = Formula.Equal(dividend, Term.Exact(TermKind.Add, Term.Exact(TermKind.Multiply, k, quotient), remainder));
        Formula below = Formula.Below(remainder, k);
        Formula above = Formula.Below(Term.Number(-divisor), remainder);
        if (seen.TryGetValue(equal.Text, out int equalStep) && seen.TryGetValue(below.Text, out int belowStep) && seen.TryGetValue(above.Text, out int aboveStep))
        {
            return new Division(dividend, divisor, quotient, remainder, (equalStep, equal), (belowStep, below), (aboveStep, above));
        }

        Formula fact = AutoProver.DivisionFact(dividend, divisor);
        int whole = writer.Add("div", Key(dividend, divisor), fact);
        equalStep = writer.Add("and-elim", CertificateWriter.Ref(whole), fact.A);
        int rest = writer.Add("and-elim", CertificateWriter.Ref(whole), fact.B);
        belowStep = writer.Add("and-elim", CertificateWriter.Ref(rest), fact.B.A);
        int bounds = writer.Add("and-elim", CertificateWriter.Ref(rest), fact.B.B);
        aboveStep = writer.Add("and-elim", CertificateWriter.Ref(bounds), fact.B.B.A);
        pool.Add((equalStep, equal));
        pool.Add((belowStep, below));
        pool.Add((aboveStep, above));
        return new Division(dividend, divisor, quotient, remainder, (equalStep, equal), (belowStep, below), (aboveStep, above));
    }

    private Level NewLevel(Division division, Term? name)
    {
        monomials.TryAdd(division.Remainder.Text, division.Remainder);
        monomials.TryAdd(division.Quotient.Text, division.Quotient);
        BigInteger low = 1 - division.Divisor;
        BigInteger high = division.Divisor - 1;
        var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
        (BigInteger? least, BigInteger? most) = (null, null);
        try
        {
            (least, most) = new Elimination(scratch, polynomial: true).Range(pool, division.Remainder);
        }
        catch (OutOfBudget)
        {
        }
        finally
        {
            writer.Spend(scratch.Work);
        }

        (int Step, Formula Fact) lower = division.Above;
        if (least is { } l && l > low && l <= high && Bound(division.Remainder, l, upper: false) is { } tighter)
        {
            (low, lower) = (l, tighter);
        }

        (int Step, Formula Fact) upper = division.Below;
        if (most is { } h && h < high && h >= low && Bound(division.Remainder, h, upper: true) is { } closer)
        {
            (high, upper) = (h, closer);
        }

        return new Level(division, name, low, high, lower, upper);
    }

    private (int Step, Formula Fact)? Bound(Term atom, BigInteger value, bool upper)
    {
        int mark = writer.Steps;
        Formula outside = upper ? Formula.Below(Term.Number(value), atom) : Formula.Below(atom, Term.Number(value));
        int assumed = writer.Add("assume", string.Empty, outside);
        if (Eliminate(pool.Append((assumed, outside))) is not int contradiction)
        {
            writer.Truncate(mark);
            return null;
        }

        Formula inside = Formula.Not(outside);
        return (writer.Add("close", Refs(assumed, contradiction), inside), inside);
    }

    private int? Eliminate(IEnumerable<(int Step, Formula Fact)> facts) =>
        new Elimination(writer, polynomial: true).Refute(facts);

    private int? Walk(int index, List<Substitution> substitutions)
    {
        if (index == levels.Count)
        {
            return Innermost(substitutions, pool);
        }

        Level level = levels[index];
        Term atom = level.Atom;
        (int Step, Formula Fact) low = level.Lower;
        for (BigInteger value = level.Low; value <= level.High; value++)
        {
            if (++cases > ProofKernel.MaxCases)
            {
                Reason = SolverReason.ResidueTooManyCases;
                throw new OutOfBudget(Reason);
            }

            Term number = Term.Number(value);
            Formula equal = Formula.Equal(atom, number);
            int assumed = writer.Add("assume", string.Empty, equal);
            var next = new List<Substitution>(substitutions);
            if (level.Name is { } name)
            {
                var shifted = new LinearForm { Constant = value };
                shifted.Coefficients.Add(level.Division.Quotient.Text, level.Division.Divisor);
                next.Add(new Substitution(name.Text, shifted, [level.Division.Equal.Step, assumed]));
            }

            next.Add(new Substitution(atom.Text, new LinearForm { Constant = value }, [assumed]));
            int? inner = level.Name is null && Inconsistent(level.Division.Equal.Fact, next)
                ? Innermost(next, [level.Division.Equal])
                : Walk(index + 1, next);
            if (inner is not int contradiction)
            {
                return null;
            }

            Formula denied = Formula.Not(equal);
            int close = writer.Add("close", Refs(assumed, contradiction), denied);
            Formula either = Formula.Or(Formula.Below(atom, number), Formula.Below(number, atom));
            int split = writer.Add("neq", CertificateWriter.Ref(close), either);
            Formula under = either.A;
            int beneath = writer.Add("assume", string.Empty, under);
            if (Eliminate([low, (beneath, under)]) is not int clash)
            {
                return null;
            }

            int notUnder = writer.Add("close", Refs(beneath, clash), Formula.Not(under));
            low = (writer.Add("or-elim", Refs(split, notUnder), either.B), either.B);
        }

        return Eliminate([low, level.Upper]);
    }

    private bool Inconsistent(Formula equality, List<Substitution> substitutions)
    {
        if (PolyForm.Literal(equality, monomials) is not { } literal || Substitute(literal.Form, substitutions) is not { } done)
        {
            return false;
        }

        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in done.Result.Coefficients.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
        }

        return divisor.IsZero ? !done.Result.Constant.IsZero : !(done.Result.Constant % divisor).IsZero;
    }

    private int? Innermost(List<Substitution> substitutions, IEnumerable<(int Step, Formula Fact)> facts)
    {
        var final = new List<(int Step, Formula Fact)>();
        foreach ((int step, Formula fact) in facts)
        {
            if (PolyForm.Literal(fact, monomials) is not { } literal || !Touches(literal.Form, substitutions))
            {
                final.Add((step, fact));
                continue;
            }

            if (Substitute(literal.Form, substitutions) is not { } done)
            {
                continue;
            }

            foreach (BigInteger sign in literal.Equality ? (BigInteger[])[BigInteger.One, BigInteger.MinusOne] : [BigInteger.One])
            {
                LinearForm sum = done.Result.Scaled(sign);
                string arguments = Citations(step, sign, done.Quotients, substitutions);
                if (!sum.HasAtoms)
                {
                    if (sum.Constant.Sign > 0)
                    {
                        return writer.Add("plin", arguments, Formula.False);
                    }

                    continue;
                }

                Formula conclusion = Formula.AtMost(PolyForm.ToTerm(PolyForm.Normalised(sum), monomials), Term.Number(BigInteger.Zero));
                final.Add((writer.Add("plin", arguments, conclusion), conclusion));
            }
        }

        return Eliminate(final);
    }

    private string Citations(int step, BigInteger sign, List<LinearForm> quotients, List<Substitution> substitutions)
    {
        var words = new List<string> { CertificateWriter.Ref(step), sign.ToString(CultureInfo.InvariantCulture) };
        for (int i = 0; i < quotients.Count; i++)
        {
            if (!quotients[i].HasAtoms && quotients[i].Constant.IsZero)
            {
                continue;
            }

            string factor = PolyForm.ToTerm(quotients[i].Scaled(-sign), monomials).Text;
            foreach (int premise in substitutions[i].Premises)
            {
                words.Add(CertificateWriter.Ref(premise));
                words.Add(factor);
            }
        }

        return string.Join(' ', words);
    }

    private static bool Touches(LinearForm form, List<Substitution> substitutions) =>
        form.Coefficients.Keys.Any(key => PolyForm.AtomsOf(key).Any(atom => substitutions.Exists(s => string.Equals(s.Atom, atom, StringComparison.Ordinal))));

    private (LinearForm Result, List<LinearForm> Quotients)? Substitute(LinearForm form, List<Substitution> substitutions)
    {
        LinearForm current = form;
        var quotients = new List<LinearForm>();
        foreach (Substitution substitution in substitutions)
        {
            if (SubstituteOne(current, substitution.Atom, substitution.Value) is not { } step)
            {
                return null;
            }

            quotients.Add(step.Quotient);
            current = step.Result;
        }

        return (current, quotients);
    }

    private (LinearForm Result, LinearForm Quotient)? SubstituteOne(LinearForm form, string atom, LinearForm value)
    {
        var result = new LinearForm { Constant = form.Constant };
        var quotient = new LinearForm();
        var atomForm = new LinearForm();
        atomForm.Coefficients.Add(atom, BigInteger.One);
        foreach ((string key, BigInteger coefficient) in form.Coefficients)
        {
            string[] parts = [.. PolyForm.AtomsOf(key)];
            int power = parts.Count(p => string.Equals(p, atom, StringComparison.Ordinal));
            LinearForm? rest = new() { Constant = coefficient };
            foreach (string part in parts.Where(p => !string.Equals(p, atom, StringComparison.Ordinal)))
            {
                var single = new LinearForm();
                single.Coefficients.Add(part, BigInteger.One);
                rest = rest is null ? null : PolyForm.Times(rest, single, monomials);
            }

            if (rest is null)
            {
                return null;
            }

            if (power == 0)
            {
                result.Add(rest, BigInteger.One);
                continue;
            }

            LinearForm? replaced = rest;
            LinearForm sum = new();
            for (int j = 0; j < power; j++)
            {
                LinearForm? term = rest;
                for (int i = 0; i < j && term is not null; i++)
                {
                    term = PolyForm.Times(term, atomForm, monomials);
                }

                for (int i = 0; i < power - 1 - j && term is not null; i++)
                {
                    term = PolyForm.Times(term, value, monomials);
                }

                if (term is null)
                {
                    return null;
                }

                sum.Add(term, BigInteger.One);
                replaced = replaced is null ? null : PolyForm.Times(replaced, value, monomials);
            }

            if (replaced is null)
            {
                return null;
            }

            result.Add(replaced, BigInteger.One);
            quotient.Add(sum, BigInteger.One);
        }

        return (result, quotient);
    }

    private static string Refs(int first, int second) => CertificateWriter.Ref(first) + " " + CertificateWriter.Ref(second);

    private sealed record Division(
        Term Dividend,
        BigInteger Divisor,
        Term Quotient,
        Term Remainder,
        (int Step, Formula Fact) Equal,
        (int Step, Formula Fact) Below,
        (int Step, Formula Fact) Above);

    private sealed record Level(Division Division, Term? Name, BigInteger Low, BigInteger High, (int Step, Formula Fact) Lower, (int Step, Formula Fact) Upper)
    {
        public Term Atom => Division.Remainder;
    }

    private sealed record Substitution(string Atom, LinearForm Value, List<int> Premises);
}
