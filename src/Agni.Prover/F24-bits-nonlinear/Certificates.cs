using System.Globalization;
using System.Numerics;
using Agni.Algebra;
using Agni.Kernel;
using AlgebraTerm = Agni.Algebra.Term;

namespace Agni.Prover;

public sealed record AlgebraAttempt(string? Certificate, string Reason, AlgebraMethod Method, long SolverSteps)
{
    public bool Found => Certificate is not null;
}

public sealed record AlgebraRefutation(AlgebraMethod Method, string Reason, string? Certificate, IReadOnlyList<string> Assumptions)
{
    public bool Found => Certificate is not null;
}

public static class AlgebraCertificates
{
    public const string KernelRefused = "the kernel refused the algebra solver's certificate";

    public const string TooLargeForKernel = "the algebra solver's certificate is too large for the kernel";

    public static AlgebraRefutation Refute(IReadOnlyList<Formula> facts, AlgebraLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(limits);
        var steps = new List<(int Step, Formula Fact)>();
        for (int i = 0; i < facts.Count; i++)
        {
            steps.Add((i + 1, facts[i]));
        }

        Outcome outcome = Solve(steps, limits, null, cancellationToken);
        return new AlgebraRefutation(outcome.Method, outcome.Reason, outcome.Standalone, outcome.Assumptions);
    }

    public static AlgebraProblem? Problem(IReadOnlyList<Formula> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return Facts.Read(facts.Select((f, i) => (i + 1, f)))?.Problem;
    }

    public static string Write(IReadOnlyList<Formula> facts, PsatzCertificate certificate)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(certificate);
        Facts read = Facts.Read(facts.Select((f, i) => (i + 1, f))) ?? throw new ArgumentException("The facts have no polynomial literals.", nameof(facts));
        return read.Standalone(certificate, null).Text;
    }

    public static KernelResult Check(IReadOnlyList<Formula> facts, string certificate)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(certificate);
        Facts read = Facts.Read(facts.Select((f, i) => (i + 1, f))) ?? throw new ArgumentException("The facts have no polynomial literals.", nameof(facts));
        return ProofKernel.Check(Formula.False.Text, read.Assumptions, certificate, ProofKernel.MaxStepBudget);
    }

    internal static Outcome Solve(IEnumerable<(int Step, Formula Fact)> literals, AlgebraLimits limits, BigInteger? huge, CancellationToken cancellationToken)
    {
        Facts? facts = Facts.Read(literals, huge ?? (BigInteger.One << limits.LargeNumberBits));
        if (facts is null)
        {
            return new Outcome(AlgebraMethod.None, Positivstellensatz.NoCertificate, null, null, []);
        }

        AlgebraSearch search = Positivstellensatz.Search(facts.Problem, limits, cancellationToken);
        if (search.Certificate is null)
        {
            return new Outcome(AlgebraMethod.None, search.Reason, null, null, facts.Assumptions) { Steps = search.Steps };
        }

        (string Text, bool Fits)? standalone = facts.Standalone(search.Certificate, limits);
        if (standalone is not { Fits: true } written)
        {
            return new Outcome(AlgebraMethod.None, TooLargeForKernel, null, null, facts.Assumptions) { Steps = search.Steps };
        }

        KernelResult verdict = ProofKernel.Check(Formula.False.Text, facts.Assumptions, written.Text, ProofKernel.MaxStepBudget);
        if (!verdict.IsAccepted)
        {
            return new Outcome(AlgebraMethod.None, KernelRefused + ": " + verdict.Reason, null, null, facts.Assumptions) { Steps = search.Steps };
        }

        return new Outcome(search.Certificate.Method, "proved", written.Text, (facts, search.Certificate), facts.Assumptions) { Steps = search.Steps };
    }

    internal sealed record Outcome(AlgebraMethod Method, string Reason, string? Standalone, (Facts Facts, PsatzCertificate Certificate)? Found, IReadOnlyList<string> Assumptions)
    {
        public long Steps { get; init; }
    }

    internal sealed class Facts
    {
        private readonly Dictionary<string, Term> monomials;

        private readonly List<string> atoms;

        private readonly List<(int Step, Formula Fact)> equalities;

        private readonly List<(int Step, Formula Fact, Term Ready)> inequalities;

        private Facts(Dictionary<string, Term> monomials, List<string> atoms, List<(int, Formula)> equalities, List<(int, Formula, Term)> inequalities, AlgebraProblem problem)
        {
            this.monomials = monomials;
            this.atoms = atoms;
            this.equalities = equalities;
            this.inequalities = inequalities;
            Problem = problem;
        }

        public AlgebraProblem Problem { get; }

        public IReadOnlyList<string> Assumptions => [.. equalities.Select(static e => e.Fact.Text).Concat(inequalities.Select(static i => i.Fact.Text))];

        public static Facts? Read(IEnumerable<(int Step, Formula Fact)> literals, BigInteger? huge = null)
        {
            var monomials = new Dictionary<string, Term>(StringComparer.Ordinal);
            var equalityForms = new List<(int, Formula, LinearForm)>();
            var inequalityForms = new List<(int, Formula, LinearForm)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach ((int step, Formula fact) in literals)
            {
                if (!seen.Add(fact.Text) || PolyForm.Literal(fact, monomials) is not { } literal || !literal.Form.HasAtoms)
                {
                    continue;
                }

                if (huge is BigInteger limit && PolyForm.Huge(literal.Form, limit))
                {
                    continue;
                }

                if (literal.Equality)
                {
                    equalityForms.Add((step, fact, literal.Form));
                }
                else
                {
                    inequalityForms.Add((step, fact, PolyForm.Normalised(literal.Form)));
                }
            }

            if (equalityForms.Count + inequalityForms.Count == 0)
            {
                return null;
            }

            var atomSet = new SortedSet<string>(StringComparer.Ordinal);
            foreach ((_, _, LinearForm form) in equalityForms.Concat(inequalityForms))
            {
                foreach (string key in form.Coefficients.Keys)
                {
                    atomSet.UnionWith(PolyForm.AtomsOf(key));
                }
            }

            List<string> atoms = [.. atomSet];
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < atoms.Count; i++)
            {
                index[atoms[i]] = i;
            }

            var inequalities = new List<(int, Formula, Term)>();
            var gs = new List<Poly>();
            foreach ((int step, Formula fact, LinearForm form) in inequalityForms)
            {
                LinearForm nonNegative = form.Scaled(BigInteger.MinusOne);
                inequalities.Add((step, fact, PolyForm.ToTerm(nonNegative, monomials)));
                gs.Add(ToPoly(nonNegative, index));
            }

            var problem = new AlgebraProblem(atoms.Count, [.. equalityForms.Select(e => ToPoly(e.Item3, index))], gs);
            return new Facts(monomials, atoms, [.. equalityForms.Select(static e => (e.Item1, e.Item2))], inequalities, problem);
        }

        public (string Text, bool Fits) Standalone(PsatzCertificate certificate, AlgebraLimits? limits)
        {
            var writer = new CertificateWriter(ProofKernel.MaxStepBudget, long.MaxValue);
            var equalitySteps = new List<int>();
            var inequalitySteps = new List<int>();
            int hyp = 1;
            foreach ((_, Formula fact) in equalities)
            {
                equalitySteps.Add(writer.Add("hyp", (hyp++).ToString(CultureInfo.InvariantCulture), fact));
            }

            foreach ((_, Formula fact, _) in inequalities)
            {
                inequalitySteps.Add(writer.Add("hyp", (hyp++).ToString(CultureInfo.InvariantCulture), fact));
            }

            bool fits = Emit(writer, certificate, equalitySteps, inequalitySteps, limits) is not null;
            return (writer.Text(), fits);
        }

        public int? Emit(CertificateWriter writer, PsatzCertificate certificate, IReadOnlyList<int>? equalitySteps = null, IReadOnlyList<int>? inequalitySteps = null, AlgebraLimits? limits = null, IReadOnlyDictionary<string, int>? currentSteps = null)
        {
            equalitySteps ??= [.. equalities.Select(e => currentSteps?[e.Fact.Text] ?? e.Step)];
            inequalitySteps ??= [.. inequalities.Select(i => currentSteps?[i.Fact.Text] ?? i.Step)];
            var direct = new List<(IReadOnlyList<int> Product, Rational Weight)>();
            var ready = new Dictionary<int, int>();
            var pairs = new Dictionary<(int, int), (int Step, Term Product)>();
            var squares = new List<(Term Square, IReadOnlyList<int> Product, Rational Weight)>();
            foreach (PsatzPiece piece in certificate.Pieces)
            {
                (Poly whole, Rational shrink) = Whole(piece.Base);
                if (whole.Terms.Any(t => !Fits(t.Coefficient.Numerator, limits)))
                {
                    return null;
                }

                Rational weight = piece.Weight * shrink * shrink;
                if (!whole.IsConstant)
                {
                    squares.Add((ToTerm(whole), piece.Product, weight));
                }
                else if (piece.Product.Count > 0)
                {
                    direct.Add((piece.Product, weight * whole.ConstantTerm * whole.ConstantTerm));
                }
            }

            BigInteger denominator = BigInteger.One;
            foreach ((_, IReadOnlyList<int> _, Rational weight) in squares)
            {
                denominator = Positivstellensatz.Lcm(denominator, weight.Denominator);
            }

            foreach ((_, Rational weight) in direct)
            {
                denominator = Positivstellensatz.Lcm(denominator, weight.Denominator);
            }

            foreach (Poly cofactor in certificate.Cofactors)
            {
                denominator = Positivstellensatz.Lcm(denominator, cofactor.DenominatorLcm());
            }

            var cited = new List<string>();
            foreach ((Term square, IReadOnlyList<int> product, Rational weight) in squares)
            {
                int step = writer.Add("sq", square.Text, Formula.AtMost(Zero, Term.Exact(TermKind.Multiply, square, square)));
                if (product.Count > 0)
                {
                    (int factStep, Term factTerm) = Product(writer, product, inequalitySteps, ready, pairs);
                    Term both = Term.Exact(TermKind.Multiply, Term.Exact(TermKind.Multiply, square, square), factTerm);
                    step = writer.Add("mul", CertificateWriter.Ref(step) + " " + CertificateWriter.Ref(factStep), Formula.AtMost(Zero, both));
                }

                BigInteger factor = (weight * Rational.FromInteger(denominator)).Numerator;
                if (!Fits(factor, limits))
                {
                    return null;
                }

                cited.Add(CertificateWriter.Ref(step) + " " + factor.ToString(CultureInfo.InvariantCulture));
            }

            foreach ((IReadOnlyList<int> product, Rational weight) in direct)
            {
                (int factStep, _) = Product(writer, product, inequalitySteps, ready, pairs);
                BigInteger factor = (weight * Rational.FromInteger(denominator)).Numerator;
                if (!Fits(factor, limits))
                {
                    return null;
                }

                cited.Add(CertificateWriter.Ref(factStep) + " " + factor.ToString(CultureInfo.InvariantCulture));
            }

            for (int i = 0; i < certificate.Used.Count; i++)
            {
                Poly factor = certificate.Cofactors[i].Scale(Rational.FromInteger(denominator));
                if (factor.Terms.Any(t => !Fits(t.Coefficient.Numerator, limits)))
                {
                    return null;
                }

                cited.Add(CertificateWriter.Ref(equalitySteps[certificate.Used[i]]) + " " + ToTerm(factor).Text);
            }

            if (cited.Count == 0)
            {
                return null;
            }

            return writer.Add("plin", string.Join(' ', cited), Formula.False);
        }

        private static Term Zero => Term.Number(BigInteger.Zero);

        private static bool Fits(BigInteger value, AlgebraLimits? limits) =>
            limits is null
            || (BigInteger.Abs(value).GetBitLength() < limits.KernelMaxBits
                && BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture).Length <= limits.KernelMaxDigits);

        private (int Step, Term Term) Product(CertificateWriter writer, IReadOnlyList<int> product, IReadOnlyList<int> inequalitySteps, Dictionary<int, int> ready, Dictionary<(int, int), (int Step, Term Product)> pairs)
        {
            if (product.Count == 1)
            {
                return Single(writer, product[0], inequalitySteps, ready);
            }

            (int, int) key = (product[0], product[1]);
            if (!pairs.TryGetValue(key, out (int Step, Term Product) known))
            {
                (int leftStep, Term left) = Single(writer, product[0], inequalitySteps, ready);
                (int rightStep, Term right) = Single(writer, product[1], inequalitySteps, ready);
                Term both = Term.Exact(TermKind.Multiply, left, right);
                known = (writer.Add("mul", CertificateWriter.Ref(leftStep) + " " + CertificateWriter.Ref(rightStep), Formula.AtMost(Zero, both)), both);
                pairs.Add(key, known);
            }

            return known;
        }

        private (int Step, Term Term) Single(CertificateWriter writer, int index, IReadOnlyList<int> inequalitySteps, Dictionary<int, int> ready)
        {
            (_, Formula fact, Term term) = inequalities[index];
            if (!ready.TryGetValue(index, out int step))
            {
                Formula wanted = Formula.AtMost(Zero, term);
                step = string.Equals(wanted.Text, fact.Text, StringComparison.Ordinal)
                    ? inequalitySteps[index]
                    : writer.Add("plin", CertificateWriter.Ref(inequalitySteps[index]) + " 1", wanted);
                ready.Add(index, step);
            }

            return (step, term);
        }

        private static (Poly Whole, Rational Shrink) Whole(Poly value)
        {
            BigInteger lcm = value.DenominatorLcm();
            BigInteger gcd = BigInteger.Zero;
            foreach (AlgebraTerm term in value.Terms)
            {
                gcd = BigInteger.GreatestCommonDivisor(gcd, (term.Coefficient * Rational.FromInteger(lcm)).Numerator);
            }

            if (gcd.IsZero)
            {
                return (value, Rational.One);
            }

            Rational multiplier = Rational.Create(lcm, gcd);
            return (value.Scale(multiplier), multiplier.Inverse());
        }

        private Term ToTerm(Poly value)
        {
            Term? sum = null;
            foreach (AlgebraTerm term in value.Terms)
            {
                BigInteger coefficient = term.Coefficient.Numerator;
                Term part;
                if (term.Monomial.IsOne)
                {
                    part = Term.Number(coefficient);
                }
                else
                {
                    Term product = MonomialTerm(term.Monomial);
                    part = coefficient.IsOne ? product : Term.Exact(TermKind.Multiply, Term.Number(coefficient), product);
                }

                sum = sum is null ? part : Term.Exact(TermKind.Add, sum, part);
            }

            return sum ?? Zero;
        }

        private Term MonomialTerm(Monomial monomial)
        {
            Term? product = null;
            for (int v = atoms.Count - 1; v >= 0; v--)
            {
                for (int e = 0; e < monomial.ExponentOf(v); e++)
                {
                    Term atom = monomials[atoms[v]];
                    product = product is null ? atom : Term.Exact(TermKind.Multiply, atom, product);
                }
            }

            return product ?? Term.Number(BigInteger.One);
        }

        private static Poly ToPoly(LinearForm form, Dictionary<string, int> index)
        {
            var terms = new List<AlgebraTerm>();
            if (!form.Constant.IsZero)
            {
                terms.Add(new AlgebraTerm(Monomial.One, Rational.FromInteger(form.Constant)));
            }

            foreach ((string key, BigInteger coefficient) in form.Coefficients)
            {
                var exponents = new int[index.Count];
                foreach (string atom in PolyForm.AtomsOf(key))
                {
                    exponents[index[atom]]++;
                }

                terms.Add(new AlgebraTerm(Monomial.FromExponents(exponents), Rational.FromInteger(coefficient)));
            }

            return Poly.FromTerms(terms);
        }
    }
}

public static class AlgebraProver
{
    public static AlgebraAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, AlgebraLimits limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(assumptions);
        ArgumentNullException.ThrowIfNull(limits);
        var writer = new CertificateWriter(AutoProver.DefaultStepBudget, AutoProver.DefaultWorkBudget, cancellationToken);
        var refuter = new Refuter(writer, AutoProver.Taken(goal, assumptions)) { Algebra = limits };
        try
        {
            var start = new List<(int Step, Formula Fact)>();
            Formula negated = Formula.Not(goal);
            start.Add((writer.Add("goal", string.Empty, negated), negated));
            for (int i = 0; i < assumptions.Count; i++)
            {
                start.Add((writer.Add("hyp", (i + 1).ToString(CultureInfo.InvariantCulture), assumptions[i]), assumptions[i]));
            }

            foreach ((Term dividend, BigInteger divisor) in AutoProver.Divisions(goal, assumptions))
            {
                Formula fact = AutoProver.DivisionFact(dividend, divisor);
                start.Add((writer.Add("div", dividend.Text + " " + divisor.ToString(CultureInfo.InvariantCulture), fact), fact));
            }

            refuter.Target = (start[0].Step, goal);
            if (refuter.Refute(new Branch(), start) is not int found)
            {
                return new AlgebraAttempt(null, refuter.SearchReason ?? "the prover found a case it could not rule out", AlgebraMethod.None, refuter.AlgebraSteps);
            }

            writer.Conclude(found);
        }
        catch (OutOfBudget budget)
        {
            return new AlgebraAttempt(null, budget.Message, AlgebraMethod.None, refuter.AlgebraSteps);
        }

        string certificate = writer.Text();
        KernelResult verdict = ProofKernel.Check(goal.Text, [.. assumptions.Select(static a => a.Text)], certificate, ProofKernel.MaxStepBudget);
        return verdict.IsAccepted
            ? new AlgebraAttempt(certificate, "proved", refuter.AlgebraMethod, refuter.AlgebraSteps)
            : new AlgebraAttempt(null, AlgebraCertificates.KernelRefused + ": " + verdict.Reason, AlgebraMethod.None, refuter.AlgebraSteps);
    }
}

internal sealed partial class Refuter
{
    public AlgebraLimits? Algebra { get; set; }

    public SolverAccount? Account { get; set; }

    public string? AlgebraReason { get; private set; }

    private string? SplitReason { get; set; }

    public string? SearchReason => AlgebraReason is null or SolverReason.NoProof
        ? SplitReason ?? AlgebraReason
        : AlgebraReason;

    public AlgebraMethod AlgebraMethod { get; private set; }

    public long AlgebraSteps { get; private set; }

    private bool SolverSpent => Account is { Spent: true };

    private void ChargeSolver(long units) => Account?.Charge(units);

    private int? LevelTwo(Branch branch)
    {
        if (Algebra is null || trial || !Worth(branch))
        {
            return null;
        }

        AlgebraCertificates.Outcome outcome = Account is { } account && Target is { } target
            ? account.Solve(target.Goal, branch.Literals, writer.CancellationToken)
            : AlgebraCertificates.Solve(branch.Literals, Algebra, null, writer.CancellationToken);
        AlgebraSteps += outcome.Steps;
        ChargeSolver(outcome.Steps);
        if (outcome.Found is not { } found)
        {
            RecordLevelTwoReason(SolverReason.Fixed(outcome.Reason));
            return null;
        }

        int mark = writer.Steps;
        if (found.Facts.Emit(writer, found.Certificate, limits: Algebra, currentSteps: branch.Seen) is not int step)
        {
            writer.Truncate(mark);
            AlgebraReason = SolverReason.CertificateTooLarge;
            return null;
        }

        if (AlgebraMethod == AlgebraMethod.None)
        {
            AlgebraMethod = outcome.Method;
        }

        return step;
    }

    private void RecordLevelTwoReason(string reason)
    {
        if (Account is null || !string.Equals(AlgebraReason, SolverReason.OutOfSteps, StringComparison.Ordinal))
        {
            AlgebraReason = reason;
        }
    }
}
