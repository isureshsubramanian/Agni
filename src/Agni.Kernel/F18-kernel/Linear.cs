using System.Numerics;

namespace Agni.Kernel;

internal sealed class Form
{
    public SortedDictionary<int, BigInteger> Atoms { get; } = [];

    public BigInteger Constant { get; set; }

    public bool HasAtoms => Atoms.Count > 0;

    public void Add(Form other, BigInteger factor)
    {
        foreach ((int atom, BigInteger coefficient) in other.Atoms)
        {
            BigInteger product = Linear.Bounded(coefficient * factor);
            BigInteger sum = Atoms.TryGetValue(atom, out BigInteger existing) ? existing + product : product;
            if (sum.IsZero)
            {
                Atoms.Remove(atom);
            }
            else
            {
                Atoms[atom] = sum;
            }
        }

        Constant += Linear.Bounded(other.Constant * factor);
    }

    public void Check()
    {
        foreach (BigInteger coefficient in Atoms.Values)
        {
            Linear.Bounded(coefficient);
        }

        Linear.Bounded(Constant);
    }
}

internal static class Linear
{
    public static BigInteger Bounded(BigInteger value)
    {
        Refusal.Unless(
            BigInteger.Abs(value).GetBitLength() <= ProofKernel.MaxBits,
            $"a number grew beyond 2^{ProofKernel.MaxBits}");
        return value;
    }

    public static long Sum(IReadOnlyList<(Node Fact, BigInteger Factor)> premises, Node result, Dictionary<int, (Form Form, bool Equality)> literals, HashSet<int> products, long workUsed)
    {
        Refusal.Unless(premises.Count > 0, "lin needs at least one cited step");
        var forms = new List<Form>(premises.Count);
        long work = workUsed;
        foreach ((Node fact, BigInteger factor) in premises)
        {
            if (!literals.TryGetValue(fact.Id, out (Form Form, bool Equality) literal))
            {
                literal = Literal(fact, products);
                literals.Add(fact.Id, literal);
            }

            (Form form, bool equality) = literal;
            Refusal.Unless(!factor.IsZero, "a lin factor may not be 0");
            Refusal.Unless(equality || factor.Sign > 0, "a lin factor for an inequality must be positive");
            forms.Add(form);
            work += 1 + form.Atoms.Count;
        }

        Refusal.Unless(work <= ProofKernel.LinWorkLimit, $"the lin work limit of {ProofKernel.LinWorkLimit} is used up");
        var sum = new Form();
        for (int i = 0; i < forms.Count; i++)
        {
            sum.Add(forms[i], premises[i].Factor);
        }

        sum.Check();
        if (result.Kind == Kind.False)
        {
            Refusal.Unless(!sum.HasAtoms, "the sum still contains unknowns, so it is not a contradiction");
            Refusal.Unless(sum.Constant.Sign > 0, "the sum is not a contradiction: its constant must be above 0");
            return work;
        }

        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in sum.Atoms.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
        }

        if (divisor.IsZero)
        {
            divisor = BigInteger.One;
        }

        (Form claimed, bool claimedEquality) = Literal(result, products);
        Refusal.Unless(!claimedEquality, "lin may conclude only false or an inequality");
        Refusal.Unless(claimed.Atoms.Count == sum.Atoms.Count, "the result does not have the atoms of the sum");
        foreach ((int atom, BigInteger coefficient) in sum.Atoms)
        {
            Refusal.Unless(
                claimed.Atoms.TryGetValue(atom, out BigInteger written) && written == coefficient / divisor,
                $"a factor of the result is not the sum's factor divided by {divisor}");
        }

        BigInteger rounded = -FloorDivide(-sum.Constant, divisor);
        Refusal.Unless(claimed.Constant <= rounded, "the result is stronger than the sum allows");
        return work;
    }

    public static BigInteger FloorDivide(BigInteger numerator, BigInteger positiveDivisor)
    {
        BigInteger quotient = BigInteger.DivRem(numerator, positiveDivisor, out BigInteger remainder);
        return remainder.Sign < 0 ? quotient - 1 : quotient;
    }

    private static (Form Form, bool Equality) Literal(Node fact, HashSet<int> products)
    {
        Node atom = fact.Kind == Kind.Not ? fact.A : fact;
        bool negated = fact.Kind == Kind.Not;
        Refusal.Unless(
            atom.Kind is Kind.Le or Kind.Lt || (atom.Kind == Kind.Eq && !negated),
            "lin works only on (<= a b), (< a b), (= a b), (not (<= a b)) and (not (< a b))");
        Form left = Normal(negated ? atom.B : atom.A, products, 0);
        left.Add(Normal(negated ? atom.A : atom.B, products, 0), BigInteger.MinusOne);
        bool strict = negated ? atom.Kind == Kind.Le : atom.Kind == Kind.Lt;
        if (strict)
        {
            left.Constant += BigInteger.One;
        }

        left.Check();
        return (left, atom.Kind == Kind.Eq);
    }

    private static Form Normal(Node term, HashSet<int> products, int depth)
    {
        Tree.Guard(depth);
        var form = new Form();
        switch (term.Kind)
        {
            case Kind.Int:
                form.Constant = term.Value;
                break;
            case Kind.Name or Kind.App or Kind.Div or Kind.Rem or Kind.Band or Kind.Bor or Kind.Bxor or Kind.Shl or Kind.Shr or Kind.Primitive:
            case Kind.Mul when products.Contains(term.Id):
                form.Atoms.Add(term.Id, BigInteger.One);
                break;
            case Kind.Add or Kind.Sub:
                form.Add(Normal(term.A, products, depth + 1), BigInteger.One);
                form.Add(Normal(term.B, products, depth + 1), term.Kind == Kind.Add ? BigInteger.One : BigInteger.MinusOne);
                break;
            case Kind.Mul:
                Form left = Normal(term.A, products, depth + 1);
                Form right = Normal(term.B, products, depth + 1);
                Refusal.Unless(!left.HasAtoms || !right.HasAtoms, "lin cannot multiply two terms that both contain unknowns");
                form.Add(left.HasAtoms ? left : right, left.HasAtoms ? right.Constant : left.Constant);
                break;
            default:
                throw new Refusal("a formula appeared where lin needs a term");
        }

        form.Check();
        return form;
    }
}
