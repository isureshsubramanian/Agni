using System.Numerics;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int MostProductSources = 10;

    private const int MostSquareAtoms = 6;

    private const int LevelOneShare = 4;

    private const long LevelOneWork = 50_000;

    private const long RoundingWork = 20_000;

    private static readonly BigInteger HugeNumber = BigInteger.One << 62;

    private readonly bool trial;

    private bool levelOneOff;

    private bool dividing;

    private Refuter(CertificateWriter writer, Refuter parent)
        : this(writer, parent.taken)
    {
        trial = true;
        spent = true;
        witnesses = parent.witnesses;
        products.UnionWith(parent.products);
    }

    private int? NonLinear(Branch branch)
    {
        if (trial)
        {
            return Divided(branch) ?? PairProducts(branch);
        }
        if (levelOneOff || !Worth(branch))
        {
            return null;
        }

        CertificateWriter fork = writer.Fork(Math.Clamp(writer.Remaining / LevelOneShare, 0, LevelOneWork));
        try
        {
            var inner = new Refuter(fork, this) { dividing = Algebra is not null };
            List<(int Step, Formula Fact)> start = inner.DivisionFacts(branch);
            if (inner.Refute(branch.Copy(), start) is int found)
            {
                writer.Adopt(fork);
                witnesses = inner.witnesses;
                products.UnionWith(inner.products);
                return found;
            }
        }
        catch (OutOfBudget)
        {
        }

        levelOneOff = true;
        writer.Spend(Math.Min(fork.Work - writer.Work, Math.Max(writer.Remaining - 1, 0)));
        return null;
    }

    private static bool Worth(Branch branch) =>
        branch.Literals.Concat(branch.Choices).SelectMany(static l => Logic.TermsOf(l.Fact)).Any(static t =>
            Logic.IsProduct(t) || (t.Kind is TermKind.Divide or TermKind.Remainder && !t.Args[1].IsNumber));

    private List<(int Step, Formula Fact)> DivisionFacts(Branch branch)
    {
        var start = new List<(int Step, Formula Fact)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Term term in branch.Literals.Concat(branch.Choices).SelectMany(static l => Logic.TermsOf(l.Fact)).ToList())
        {
            if (term.Kind is not (TermKind.Divide or TermKind.Remainder) || term.Args[1].IsNumber || !seen.Add(term.Args[0].Text + " " + term.Args[1].Text))
            {
                continue;
            }

            if (NonZero(branch, term.Args[1]) is int nonZero)
            {
                Formula fact = DivisionByTerm(term.Args[0], term.Args[1]);
                start.Add((writer.Add("divt", CertificateWriter.Ref(nonZero) + " " + term.Args[0].Text, fact), fact));
            }
        }

        return start;
    }

    private int? NonZero(Branch branch, Term divisor)
    {
        Formula equal = Formula.Equal(divisor, Term.Number(BigInteger.Zero));
        Formula wanted = Formula.Not(equal);
        if (branch.Seen.TryGetValue(wanted.Text, out int known))
        {
            return known;
        }

        int mark = writer.Steps;
        int assumed = writer.Add("assume", string.Empty, equal);
        if (new Elimination(writer, products).Refute(branch.Literals.Append((assumed, equal))) is not int contradiction)
        {
            writer.Truncate(mark);
            return null;
        }

        return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), wanted);
    }

    public static Formula DivisionByTerm(Term a, Term b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        Term zero = Term.Number(BigInteger.Zero);
        Term q = Term.Exact(TermKind.Divide, a, b);
        Term r = Term.Exact(TermKind.Remainder, a, b);
        Term minusB = Term.Exact(TermKind.Subtract, zero, b);
        Formula positive = Formula.Implies(Formula.Below(zero, b), Formula.And(Formula.Below(r, b), Formula.Below(minusB, r)));
        Formula negative = Formula.Implies(Formula.Below(b, zero), Formula.And(Formula.Below(b, r), Formula.Below(r, minusB)));
        return Formula.And(
            Formula.Equal(a, Term.Exact(TermKind.Add, Term.Exact(TermKind.Multiply, b, q), r)),
            Formula.And(
                Formula.Implies(Formula.AtMost(zero, a), Formula.AtMost(zero, r)),
                Formula.And(
                    Formula.Implies(Formula.AtMost(a, zero), Formula.AtMost(r, zero)),
                    Formula.And(positive, negative))));
    }

    private int? PairProducts(Branch branch)
    {
        var monomials = new Dictionary<string, Term>(StringComparer.Ordinal);
        var sources = new List<Source>();
        int most = 0;
        foreach ((int step, Formula fact) in branch.Literals)
        {
            if (PolyForm.Literal(fact, monomials) is not { } literal)
            {
                continue;
            }

            most = Math.Max(most, PolyForm.Degree(literal.Form));
            LinearForm form = literal.Equality ? literal.Form : PolyForm.Normalised(literal.Form);
            if (form.HasAtoms && !PolyForm.Huge(form, HugeNumber) && sources.Count < MostProductSources)
            {
                sources.Add(new Source(step, fact, form, literal.Equality));
            }
        }

        int mark = writer.Steps;
        var extra = new List<(int Step, Formula Fact)>();
        try
        {
            if (Close(branch, extra) is int identity)
            {
                return identity;
            }

            if (most < 2)
            {
                return null;
            }

            Squares(branch, monomials, extra);
            if (Close(branch, extra) is int squared)
            {
                return squared;
            }

            Pairs(sources, monomials, most, extra);
            if (Close(branch, extra) is int paired)
            {
                return paired;
            }
        }
        catch (OutOfBudget) when (writer.Remaining > 0)
        {
        }

        writer.Truncate(mark);
        return null;
    }

    private int? Divided(Branch branch)
    {
        if (!dividing)
        {
            return null;
        }

        CertificateWriter fork = writer.Fork(Math.Clamp(writer.Remaining / 2, 0, RoundingWork));
        try
        {
            var inner = new Refuter(fork, this);
            if (inner.Rounding(branch) is int found)
            {
                writer.Adopt(fork);
                return found;
            }
        }
        catch (OutOfBudget)
        {
        }

        writer.Spend(Math.Min(fork.Work - writer.Work, Math.Max(writer.Remaining - 1, 0)));
        return null;
    }

    private int? Rounding(Branch branch)
    {
        var monomials = new Dictionary<string, Term>(StringComparer.Ordinal);
        foreach (Rounded candidate in Divisibility.Candidates(branch.Literals, monomials))
        {
            int mark = writer.Steps;
            try
            {
                if (Round(branch, candidate, monomials) is int done)
                {
                    return done;
                }
            }
            catch (OutOfBudget) when (writer.Remaining > 0)
            {
            }

            writer.Truncate(mark);
        }

        return null;
    }

    private int? Round(Branch branch, Rounded candidate, Dictionary<string, Term> monomials)
    {
        var extra = new List<(int Step, Formula Fact)>();
        foreach ((int step, Term factor) in candidate.Uses)
        {
            if (branch.Literals.Find(l => l.Step == step) is not { Fact: { } equality } || PolyForm.Literal(equality, monomials) is not { Equality: true } literal || PolyForm.Of(factor, monomials) is not { } multiplier || PolyForm.Times(literal.Form, multiplier, monomials) is not { } product)
            {
                return null;
            }

            foreach ((Term f, LinearForm form) in new[] { (factor, product), (Term.Exact(TermKind.Subtract, Term.Number(BigInteger.Zero), factor), product.Scaled(BigInteger.MinusOne)) })
            {
                Formula fact = Formula.AtMost(PolyForm.ToTerm(PolyForm.Normalised(form), monomials), Term.Number(BigInteger.Zero));
                extra.Add((writer.Add("plin", CertificateWriter.Ref(step) + " " + f.Text, fact), fact));
            }
        }

        (int Step, Term Term)? scale = null;
        if (!candidate.Divisor.IsNumber && (scale = Positive(branch, candidate.Divisor, monomials)) is null)
        {
            return null;
        }

        Term quotient = PolyForm.ToTerm(candidate.Quotient, monomials);
        var known = new List<(int Step, Formula Fact)>(extra);
        foreach (Formula side in new[] { Formula.AtMost(Term.Number(BigInteger.One), quotient), Formula.AtMost(quotient, Term.Number(BigInteger.MinusOne)) })
        {
            int assumed = writer.Add("assume", string.Empty, side);
            var inside = new List<(int Step, Formula Fact)> { (assumed, side) };
            Scaled(scale, assumed, side, monomials, inside);
            if (new Elimination(writer, polynomial: true).Refute(branch.Literals.Concat(extra).Concat(inside)) is not int contradiction)
            {
                return null;
            }

            Formula denied = Formula.Not(side);
            int closed = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), denied);
            known.Add((closed, denied));
            Scaled(scale, closed, denied, monomials, known);
        }

        return new Elimination(writer, polynomial: true).Refute(branch.Literals.Concat(known));
    }

    private void Scaled((int Step, Term Term)? scale, int step, Formula fact, Dictionary<string, Term> monomials, List<(int Step, Formula Fact)> into)
    {
        if (scale is not { } positive || PolyForm.Literal(fact, monomials) is not { } literal)
        {
            return;
        }

        Term x = PolyForm.ToTerm(PolyForm.Normalised(literal.Form).Scaled(BigInteger.MinusOne), monomials);
        Formula ready = Formula.AtMost(Term.Number(BigInteger.Zero), x);
        int readyStep = writer.Add("plin", CertificateWriter.Ref(step) + " 1", ready);
        Formula product = Formula.AtMost(Term.Number(BigInteger.Zero), Term.Exact(TermKind.Multiply, positive.Term, x));
        into.Add((readyStep, ready));
        into.Add((writer.Add("mul", CertificateWriter.Ref(positive.Step) + " " + CertificateWriter.Ref(readyStep), product), product));
    }

    private (int Step, Term Term)? Positive(Branch branch, Term divisor, Dictionary<string, Term> monomials)
    {
        if (PolyForm.Of(divisor, monomials) is not { } form)
        {
            return null;
        }

        Term zero = Term.Number(BigInteger.Zero);
        foreach ((int step, Formula fact) in branch.Literals)
        {
            if (PolyForm.Literal(fact, monomials) is not { Equality: false } literal)
            {
                continue;
            }

            foreach ((BigInteger sign, Term s) in new[] { (BigInteger.MinusOne, divisor), (BigInteger.One, Term.Exact(TermKind.Subtract, zero, divisor)) })
            {
                LinearForm wanted = form.Scaled(sign);
                wanted.Constant += BigInteger.One;
                if (!string.Equals(wanted.Key(), literal.Form.Key(), StringComparison.Ordinal) || wanted.Constant != literal.Form.Constant)
                {
                    continue;
                }

                Formula positive = Formula.Below(zero, s);
                return string.Equals(positive.Text, fact.Text, StringComparison.Ordinal)
                    ? (step, s)
                    : (writer.Add("plin", CertificateWriter.Ref(step) + " 1", positive), s);
            }
        }

        return null;
    }

    private int? Close(Branch branch, List<(int Step, Formula Fact)> extra) =>
        new Elimination(writer, polynomial: true).Refute(branch.Literals.Concat(extra));

    private void Squares(Branch branch, Dictionary<string, Term> monomials, List<(int Step, Formula Fact)> extra)
    {
        var atoms = new SortedSet<string>(StringComparer.Ordinal);
        foreach ((_, Formula fact) in branch.Literals)
        {
            if (PolyForm.Literal(fact, monomials) is not { } literal)
            {
                continue;
            }

            foreach (string key in literal.Form.Coefficients.Keys.Where(static k => PolyForm.Degree(k) >= 2))
            {
                atoms.UnionWith(PolyForm.AtomsOf(key));
            }
        }

        List<Term> chosen = [.. atoms.Take(MostSquareAtoms).Select(a => monomials[a])];
        var terms = new List<Term>(chosen);
        for (int i = 0; i < chosen.Count; i++)
        {
            for (int j = i + 1; j < chosen.Count; j++)
            {
                terms.Add(Term.Exact(TermKind.Subtract, chosen[i], chosen[j]));
                terms.Add(Term.Exact(TermKind.Add, chosen[i], chosen[j]));
            }
        }

        foreach (Term t in terms)
        {
            Formula fact = Formula.AtMost(Term.Number(BigInteger.Zero), Term.Exact(TermKind.Multiply, t, t));
            extra.Add((writer.Add("sq", t.Text, fact), fact));
        }
    }

    private void Pairs(List<Source> sources, Dictionary<string, Term> monomials, int most, List<(int Step, Formula Fact)> extra)
    {
        for (int i = 0; i < sources.Count; i++)
        {
            for (int j = i; j < sources.Count; j++)
            {
                Source a = sources[i].Equality || !sources[j].Equality ? sources[i] : sources[j];
                Source b = ReferenceEquals(a, sources[i]) ? sources[j] : sources[i];
                if (PolyForm.Degree(a.Form) + PolyForm.Degree(b.Form) > most)
                {
                    continue;
                }

                if (a.Equality)
                {
                    EqualityTimes(a, b, monomials, extra);
                }
                else
                {
                    Formula fact = Formula.AtMost(Term.Number(BigInteger.Zero), Term.Exact(TermKind.Multiply, NonNegative(a, monomials), NonNegative(b, monomials)));
                    extra.Add((writer.Add("mul", CertificateWriter.Ref(a.Ready) + " " + CertificateWriter.Ref(b.Ready), fact), fact));
                }
            }
        }
    }

    private void EqualityTimes(Source equality, Source other, Dictionary<string, Term> monomials, List<(int Step, Formula Fact)> extra)
    {
        Term factor = other.Equality ? PolyForm.ToTerm(other.Form, monomials) : PolyForm.ToTerm(other.Form.Scaled(BigInteger.MinusOne), monomials);
        LinearForm? factorForm = PolyForm.Of(factor, monomials);
        LinearForm? product = factorForm is null ? null : PolyForm.Times(equality.Form, factorForm, monomials);
        if (product is null || !product.HasAtoms)
        {
            return;
        }

        foreach ((Term f, LinearForm form) in new[] { (factor, product), (Term.Exact(TermKind.Subtract, Term.Number(BigInteger.Zero), factor), product.Scaled(BigInteger.MinusOne)) })
        {
            Formula fact = Formula.AtMost(PolyForm.ToTerm(PolyForm.Normalised(form), monomials), Term.Number(BigInteger.Zero));
            extra.Add((writer.Add("plin", CertificateWriter.Ref(equality.Step) + " " + f.Text, fact), fact));
        }
    }

    private Term NonNegative(Source source, Dictionary<string, Term> monomials)
    {
        Term x = PolyForm.ToTerm(source.Form.Scaled(BigInteger.MinusOne), monomials);
        if (source.Ready == 0)
        {
            Formula fact = Formula.AtMost(Term.Number(BigInteger.Zero), x);
            source.Ready = string.Equals(fact.Text, source.Fact.Text, StringComparison.Ordinal)
                ? source.Step
                : writer.Add("plin", CertificateWriter.Ref(source.Step) + " 1", fact);
        }

        return x;
    }

    private sealed class Source(int step, Formula fact, LinearForm form, bool equality)
    {
        public int Step { get; } = step;

        public Formula Fact { get; } = fact;

        public LinearForm Form { get; } = form;

        public bool Equality { get; } = equality;

        public int Ready { get; set; }
    }
}
