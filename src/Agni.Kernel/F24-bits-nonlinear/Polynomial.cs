using System.Numerics;

namespace Agni.Kernel;

internal sealed class Poly
{
    private readonly Dictionary<string, (int[] Atoms, BigInteger Coefficient)> terms = new(StringComparer.Ordinal);

    public IEnumerable<(int[] Atoms, BigInteger Coefficient)> Terms => terms.Values;

    public BigInteger Constant => terms.TryGetValue(string.Empty, out (int[] Atoms, BigInteger Coefficient) term) ? term.Coefficient : BigInteger.Zero;

    public long Size => terms.ContainsKey(string.Empty) ? terms.Count : terms.Count + 1;

    public bool HasAtoms => Size > 1;

    public static Poly Number(BigInteger value)
    {
        var form = new Poly();
        form.Add([], value);
        return form.Checked();
    }

    public static Poly Atom(int id)
    {
        var form = new Poly();
        form.Add([id], BigInteger.One);
        return form;
    }

    public static Poly Sum(Poly a, Poly b, BigInteger factor)
    {
        var form = new Poly();
        foreach ((int[] atoms, BigInteger coefficient) in a.Terms)
        {
            form.Add(atoms, coefficient);
        }

        foreach ((int[] atoms, BigInteger coefficient) in b.Terms)
        {
            form.Add(atoms, coefficient * factor);
        }

        return form;
    }

    public static Poly Times(Poly a, Poly b)
    {
        var form = new Poly();
        foreach ((int[] left, BigInteger x) in a.Terms)
        {
            foreach ((int[] right, BigInteger y) in b.Terms)
            {
                int[] atoms = [.. left, .. right];
                Array.Sort(atoms);
                form.Add(atoms, x * y);
            }
        }

        return form.Checked();
    }

    public bool Coefficient(int[] atoms, out BigInteger coefficient)
    {
        bool found = terms.TryGetValue(string.Join(',', atoms), out (int[] Atoms, BigInteger Coefficient) term);
        coefficient = term.Coefficient;
        return found;
    }

    public void Add(int[] atoms, BigInteger coefficient)
    {
        string key = string.Join(',', atoms);
        BigInteger sum = terms.TryGetValue(key, out (int[] Atoms, BigInteger Coefficient) term) ? term.Coefficient + coefficient : coefficient;
        if (sum.IsZero)
        {
            terms.Remove(key);
        }
        else
        {
            terms[key] = (atoms, sum);
        }
    }

    public Poly Checked()
    {
        Refusal.Unless(terms.Count <= ProofKernel.MaxMonomials, $"a polynomial may have at most {ProofKernel.MaxMonomials} monomials");
        foreach ((int[] atoms, BigInteger coefficient) in terms.Values)
        {
            Linear.Bounded(coefficient);
            Refusal.Unless(atoms.Length <= ProofKernel.MaxDegree, $"a monomial may have degree at most {ProofKernel.MaxDegree}");
        }

        return this;
    }
}

internal sealed class Polynomials
{
    private readonly Dictionary<int, (Poly Form, long Cost)> known = [];

    public long Used { get; set; }

    public void Charge(long units)
    {
        Used += units;
        Refusal.Unless(Used <= ProofKernel.PolyWorkLimit, $"the polynomial work limit of {ProofKernel.PolyWorkLimit} is used up");
    }

    public Poly Of(Node term, int depth)
    {
        Tree.Guard(depth);
        if (known.TryGetValue(term.Id, out (Poly Form, long Cost) seen))
        {
            Charge(seen.Cost);
            return seen.Form;
        }

        long before = Used;
        Poly form;
        switch (term.Kind)
        {
            case Kind.Int:
                form = Poly.Number(term.Value);
                break;
            case Kind.Name or Kind.App or Kind.Div or Kind.Rem or Kind.Band or Kind.Bor or Kind.Bxor or Kind.Shl or Kind.Shr or Kind.Primitive:
                form = Poly.Atom(term.Id);
                break;
            case Kind.Add or Kind.Sub:
                Poly a = Of(term.A, depth + 1);
                Poly b = Of(term.B, depth + 1);
                form = Poly.Sum(a, b, term.Kind == Kind.Add ? BigInteger.One : BigInteger.MinusOne).Checked();
                break;
            case Kind.Mul:
                Poly left = Of(term.A, depth + 1);
                Poly right = Of(term.B, depth + 1);
                Charge(left.Size * right.Size);
                form = Poly.Times(left, right);
                break;
            default:
                throw new Refusal("a formula appeared where plin needs a term");
        }

        known.Add(term.Id, (form, Used - before));
        return form;
    }

    public (Poly Form, bool Equality) Literal(Node fact)
    {
        bool negated = fact.Kind == Kind.Not;
        Node atom = negated ? fact.A : fact;
        Refusal.Unless(
            atom.Kind is Kind.Le or Kind.Lt || (atom.Kind == Kind.Eq && !negated),
            "plin works only on (<= a b), (< a b), (= a b), (not (<= a b)) and (not (< a b))");
        Poly left = Of(negated ? atom.B : atom.A, 0);
        Poly right = Of(negated ? atom.A : atom.B, 0);
        Poly form = Poly.Sum(left, right, BigInteger.MinusOne);
        if (negated ? atom.Kind == Kind.Le : atom.Kind == Kind.Lt)
        {
            form.Add([], BigInteger.One);
        }

        return (form.Checked(), atom.Kind == Kind.Eq);
    }
}
