using System.Globalization;
using System.Numerics;
using System.Text;
using Agni.Algebra;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private int? RefuteInteger(Branch branch)
    {
        if (Account is not { } account)
        {
            return null;
        }

        var atoms = new Dictionary<string, Term>(StringComparer.Ordinal);
        var facts = new List<(LinearForm Form, bool Equality, int Step)>();
        foreach ((int step, Formula fact) in branch.Literals)
        {
            if (LinearForm.Literal(fact, atoms, products) is { } literal)
            {
                facts.Add((literal.Form, literal.Equality, step));
            }
        }

        Term[] variables = [.. facts.SelectMany(static fact => fact.Form.Coefficients.Keys)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(key => atoms[key])];
        if (variables.Length == 0 || variables.Length > account.Budget.LpMaxColumns)
        {
            return null;
        }

        if (account.Spent)
        {
            AlgebraReason = SolverReason.OutOfSteps;
            return null;
        }

        IntegerSearchResult result = IntegerCuts.Search(facts, variables, account, writer.CancellationToken);
        AlgebraSteps += result.Work;
        ChargeSolver(result.Work);
        if (result.Tree is { } tree)
        {
            int mark = writer.Steps;
            try
            {
                return IntegerCuts.Emit(writer, tree, variables, [.. facts.Select(static fact => fact.Step)]);
            }
            catch (OutOfBudget)
            {
                writer.Truncate(mark);
                AlgebraReason = SolverReason.OutOfSteps;
                throw;
            }
        }

        if (result.Status == LpStatus.OutOfSteps)
        {
            AlgebraReason = SolverReason.OutOfSteps;
        }

        return null;
    }
}

internal sealed class LinearForm
{
    public SortedDictionary<string, BigInteger> Coefficients { get; } = new(StringComparer.Ordinal);

    public BigInteger Constant { get; set; }

    public bool HasAtoms => Coefficients.Count > 0;

    public void Add(LinearForm other, BigInteger factor)
    {
        foreach ((string atom, BigInteger coefficient) in other.Coefficients)
        {
            BigInteger sum = (Coefficients.TryGetValue(atom, out BigInteger existing) ? existing : BigInteger.Zero) + (coefficient * factor);
            if (sum.IsZero)
            {
                Coefficients.Remove(atom);
            }
            else
            {
                Coefficients[atom] = sum;
            }
        }

        Constant += other.Constant * factor;
    }

    public LinearForm Scaled(BigInteger factor)
    {
        var result = new LinearForm();
        result.Add(this, factor);
        return result;
    }

    public string Key()
    {
        var builder = new StringBuilder();
        foreach ((string atom, BigInteger coefficient) in Coefficients)
        {
            builder.Append(coefficient.ToString(CultureInfo.InvariantCulture)).Append('*').Append(atom).Append(';');
        }

        return builder.ToString();
    }

    public static LinearForm? Of(Term term, Dictionary<string, Term> atoms, IReadOnlySet<string>? products)
    {
        var form = new LinearForm();
        if (Logic.IsProduct(term) && (products is null || products.Contains(term.Text)))
        {
            atoms.TryAdd(term.Text, term);
            form.Coefficients.Add(term.Text, BigInteger.One);
            return form;
        }

        switch (term.Kind)
        {
            case TermKind.Number:
                form.Constant = term.Value;
                return form;
            case TermKind.Name or TermKind.Apply or TermKind.Divide or TermKind.Remainder:
                atoms.TryAdd(term.Text, term);
                form.Coefficients.Add(term.Text, BigInteger.One);
                return form;
            case TermKind.Add or TermKind.Subtract:
            {
                LinearForm? left = Of(term.Args[0], atoms, products);
                LinearForm? right = Of(term.Args[1], atoms, products);
                if (left is null || right is null)
                {
                    return null;
                }

                left.Add(right, term.Kind == TermKind.Add ? BigInteger.One : BigInteger.MinusOne);
                return left;
            }

            case TermKind.Multiply:
            {
                LinearForm? left = Of(term.Args[0], atoms, products);
                LinearForm? right = Of(term.Args[1], atoms, products);
                if (left is null || right is null || (left.HasAtoms && right.HasAtoms))
                {
                    return null;
                }

                return left.HasAtoms ? left.Scaled(right.Constant) : right.Scaled(left.Constant);
            }

            default:
                return null;
        }
    }

    public static bool IsLiteral(Formula fact) =>
        fact.Kind is FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal
            || (fact.Kind == FormulaKind.Not && fact.A.Kind is FormulaKind.AtMost or FormulaKind.Below);

    public static (LinearForm Form, bool Equality)? Literal(Formula fact, Dictionary<string, Term> atoms, IReadOnlySet<string>? products)
    {
        if (!IsLiteral(fact))
        {
            return null;
        }

        bool negated = fact.Kind == FormulaKind.Not;
        Formula atom = negated ? fact.A : fact;
        LinearForm? left = Of(negated ? atom.Right : atom.Left, atoms, products);
        LinearForm? right = Of(negated ? atom.Left : atom.Right, atoms, products);
        if (left is null || right is null)
        {
            return null;
        }

        left.Add(right, BigInteger.MinusOne);
        bool strict = negated ? atom.Kind == FormulaKind.AtMost : atom.Kind == FormulaKind.Below;
        if (strict)
        {
            left.Constant += BigInteger.One;
        }

        return (left, atom.Kind == FormulaKind.Equal);
    }
}

internal sealed class Constraint
{
    private readonly int shape;

    public Constraint(int[] atoms, BigInteger[] coefficients, BigInteger constant, int step, BigInteger factor)
        : this(atoms, coefficients, constant)
    {
        Step = step;
        Factor = factor;
    }

    public Constraint(int[] atoms, BigInteger[] coefficients, BigInteger constant, IReadOnlyList<(Constraint Part, BigInteger Factor)> parts)
        : this(atoms, coefficients, constant) => Parts = parts;

    private Constraint(int[] atoms, BigInteger[] coefficients, BigInteger constant)
    {
        Atoms = atoms;
        Coefficients = coefficients;
        Constant = constant;
        var hash = new HashCode();
        for (int i = 0; i < atoms.Length; i++)
        {
            hash.Add(atoms[i]);
            hash.Add(coefficients[i]);
        }

        shape = hash.ToHashCode();
    }

    public static IEqualityComparer<Constraint> SameShape { get; } = new ShapeComparer();

    public int[] Atoms { get; }

    public BigInteger[] Coefficients { get; }

    public BigInteger Constant { get; }

    public int Step { get; }

    public BigInteger Factor { get; }

    public IReadOnlyList<(Constraint Part, BigInteger Factor)>? Parts { get; }

    public int Emitted { get; set; }

    public bool HasAtoms => Atoms.Length > 0;

    public bool IsContradiction => !HasAtoms && Constant.Sign > 0;

    public BigInteger Of(int atom)
    {
        int at = Array.BinarySearch(Atoms, atom);
        return at < 0 ? BigInteger.Zero : Coefficients[at];
    }

    private sealed class ShapeComparer : IEqualityComparer<Constraint>
    {
        public bool Equals(Constraint? x, Constraint? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.shape == y.shape
                && x.Atoms.AsSpan().SequenceEqual(y.Atoms) && x.Coefficients.AsSpan().SequenceEqual(y.Coefficients));

        public int GetHashCode(Constraint obj) => obj.shape;
    }
}

internal sealed class Elimination
{
    private const int MaxConstraints = 4000;

    private const int NoAtom = -1;

    private const string Target = "#target";

    private readonly CertificateWriter writer;

    private readonly Dictionary<string, Term> atoms = new(StringComparer.Ordinal);

    private readonly IReadOnlySet<string> products;

    private readonly bool polynomial;

    private string[] names = [];

    private int[] sumAtoms = [];

    private BigInteger[] sumCoefficients = [];

    private bool exactFirst;

    public Elimination(CertificateWriter writer, IReadOnlySet<string> products)
    {
        this.writer = writer;
        this.products = products;
    }

    public Elimination(CertificateWriter writer, bool polynomial)
        : this(writer, new HashSet<string>(StringComparer.Ordinal))
    {
        this.polynomial = polynomial;
    }

    private string Rule => polynomial ? "plin" : "lin";

    public int? Refute(IEnumerable<(int Step, Formula Fact)> literals)
    {
        List<Constraint> current = Constraints(Forms(literals));
        if (Eliminate(current, NoAtom) is { } found && found.Find(static c => c.IsContradiction) is { } contradiction)
        {
            return EmitFalse(contradiction);
        }

        exactFirst = OnlyScaled(current);
        return exactFirst && Eliminate(current, NoAtom) is { } again && again.Find(static c => c.IsContradiction) is { } second ? EmitFalse(second) : null;
    }

    public (BigInteger? Low, BigInteger? High) Range(IEnumerable<(int Step, Formula Fact)> literals, Term term)
    {
        if (LinearForm.Of(term, atoms, products) is not { } form)
        {
            return (null, null);
        }

        List<(LinearForm Form, int Step, BigInteger Factor)> forms = Forms(literals);
        LinearForm above = form.Scaled(BigInteger.One);
        above.Coefficients.Add(Target, BigInteger.MinusOne);
        forms.Add((above, 0, BigInteger.One));
        forms.Add((above.Scaled(BigInteger.MinusOne), 0, BigInteger.MinusOne));
        List<Constraint> current = Constraints(forms);
        int target = Array.BinarySearch(names, Target, StringComparer.Ordinal);
        if (Eliminate(current, target) is not { } left || left.Exists(static c => c.IsContradiction))
        {
            return (null, null);
        }

        BigInteger? low = null;
        BigInteger? high = null;
        foreach (Constraint constraint in left)
        {
            if (constraint.Atoms.Length != 1 || constraint.Atoms[0] != target)
            {
                continue;
            }

            BigInteger c = constraint.Coefficients[0];
            if (c.Sign > 0)
            {
                BigInteger bound = FloorDivide(-constraint.Constant, c);
                high = high is { } h && h <= bound ? h : bound;
            }
            else
            {
                BigInteger bound = -FloorDivide(-constraint.Constant, -c);
                low = low is { } l && l >= bound ? l : bound;
            }
        }

        return (low, high);
    }

    private List<(LinearForm Form, int Step, BigInteger Factor)> Forms(IEnumerable<(int Step, Formula Fact)> literals)
    {
        var forms = new List<(LinearForm Form, int Step, BigInteger Factor)>();
        foreach ((int step, Formula fact) in literals)
        {
            if ((polynomial ? PolyForm.Literal(fact, atoms) : LinearForm.Literal(fact, atoms, products)) is not { } literal)
            {
                continue;
            }

            forms.Add((literal.Form, step, BigInteger.One));
            if (literal.Equality)
            {
                forms.Add((literal.Form.Scaled(BigInteger.MinusOne), step, BigInteger.MinusOne));
            }
        }

        return forms;
    }

    private List<Constraint> Constraints(List<(LinearForm Form, int Step, BigInteger Factor)> forms)
    {
        names = [.. forms.SelectMany(static f => f.Form.Coefficients.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        sumAtoms = new int[names.Length];
        sumCoefficients = new BigInteger[names.Length];
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
        {
            index.Add(names[i], i);
        }

        var constraints = new List<Constraint>(forms.Count);
        foreach ((LinearForm form, int step, BigInteger factor) in forms)
        {
            var written = new Constraint([.. form.Coefficients.Keys.Select(name => index[name])], [.. form.Coefficients.Values], form.Constant, step, factor);
            BigInteger divisor = CommonDivisor(written.Coefficients);
            constraints.Add(divisor <= BigInteger.One ? written
                : new Constraint(written.Atoms, Divided(written.Coefficients, divisor), CeilingDivide(written.Constant, divisor), [(written, BigInteger.One)]));
        }

        return constraints;
    }

    private List<Constraint>? Eliminate(List<Constraint> current, int keep)
    {
        var counts = new AtomCounts(names.Length);
        bool grown = true;
        while (true)
        {
            if (grown)
            {
                current = Strongest(current);
                if (current.Exists(static c => c.IsContradiction))
                {
                    return current;
                }

                counts.Clear();
                current.ForEach(row => counts.Add(row, 1));
            }

            int atom = Choose(counts, keep);
            if (atom == NoAtom)
            {
                return keep == NoAtom ? null : current;
            }

            var next = new List<Constraint>(current.Count);
            var positive = new List<(Constraint Row, BigInteger Coefficient)>();
            var negative = new List<(Constraint Row, BigInteger Coefficient)>();
            foreach (Constraint constraint in current)
            {
                BigInteger coefficient = constraint.Of(atom);
                if (coefficient.IsZero)
                {
                    next.Add(constraint);
                }
                else if (coefficient.Sign > 0)
                {
                    positive.Add((constraint, coefficient));
                }
                else
                {
                    negative.Add((constraint, -coefficient));
                }

                if (!coefficient.IsZero)
                {
                    counts.Add(constraint, -1);
                }
            }

            int kept = next.Count;

            foreach ((Constraint up, BigInteger p) in positive)
            {
                foreach ((Constraint down, BigInteger n) in negative)
                {
                    writer.Spend(1 + up.Atoms.Length + down.Atoms.Length);
                    BigInteger divisor = BigInteger.GreatestCommonDivisor(p, n);
                    if (Combined(up, n / divisor, down, p / divisor) is { } sum)
                    {
                        next.Add(sum);
                    }
                }
            }

            if (next.Count > MaxConstraints)
            {
                throw new OutOfBudget("the whole-number search grew beyond " + MaxConstraints.ToString(CultureInfo.InvariantCulture) + " facts");
            }

            grown = next.Count > kept;
            current = next;
        }
    }

    private static List<Constraint> Strongest(List<Constraint> constraints)
    {
        var places = new Dictionary<Constraint, int>(constraints.Count, Constraint.SameShape);
        var best = new List<Constraint>(constraints.Count);
        foreach (Constraint constraint in constraints)
        {
            if (!constraint.HasAtoms && constraint.Constant.Sign <= 0)
            {
                continue;
            }

            if (places.TryAdd(constraint, best.Count))
            {
                best.Add(constraint);
            }
            else if (places[constraint] is int place && constraint.Constant > best[place].Constant)
            {
                best[place] = constraint;
            }
        }

        return best;
    }

    private static bool OnlyScaled(List<Constraint> constraints)
    {
        var unit = new HashSet<int>();
        var scaled = new HashSet<int>();
        foreach (Constraint constraint in constraints)
        {
            for (int i = 0; i < constraint.Atoms.Length; i++)
            {
                (BigInteger.Abs(constraint.Coefficients[i]).IsOne ? unit : scaled).Add(constraint.Atoms[i]);
            }
        }

        return !scaled.IsSubsetOf(unit);
    }

    private int Choose(AtomCounts counts, int keep)
    {
        int exact = exactFirst ? counts.Cheapest(keep, exact: true) : NoAtom;
        return exact == NoAtom ? counts.Cheapest(keep, exact: false) : exact;
    }

    private Constraint? Combined(Constraint up, BigInteger upFactor, Constraint down, BigInteger downFactor)
    {
        int count = 0;
        int i = 0;
        int j = 0;
        while (i < up.Atoms.Length || j < down.Atoms.Length)
        {
            int left = i < up.Atoms.Length ? up.Atoms[i] : int.MaxValue;
            int right = j < down.Atoms.Length ? down.Atoms[j] : int.MaxValue;
            BigInteger sum = left <= right ? up.Coefficients[i++] * upFactor : BigInteger.Zero;
            if (right <= left)
            {
                sum += down.Coefficients[j++] * downFactor;
            }

            if (!sum.IsZero)
            {
                sumAtoms[count] = Math.Min(left, right);
                sumCoefficients[count++] = sum;
            }
        }

        BigInteger constant = (up.Constant * upFactor) + (down.Constant * downFactor);
        if (count == 0 && constant.Sign <= 0)
        {
            return null;
        }

        ReadOnlySpan<BigInteger> coefficients = sumCoefficients.AsSpan(0, count);
        BigInteger divisor = CommonDivisor(coefficients);
        return new Constraint(sumAtoms[..count], divisor <= BigInteger.One ? coefficients.ToArray() : Divided(coefficients, divisor),
            CeilingDivide(constant, divisor), [(up, upFactor), (down, downFactor)]);
    }

    private static BigInteger CommonDivisor(ReadOnlySpan<BigInteger> coefficients)
    {
        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in coefficients)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
            if (divisor.IsOne)
            {
                return divisor;
            }
        }

        return divisor;
    }

    private static BigInteger[] Divided(ReadOnlySpan<BigInteger> coefficients, BigInteger divisor)
    {
        var divided = new BigInteger[coefficients.Length];
        for (int i = 0; i < divided.Length; i++)
        {
            divided[i] = coefficients[i] / divisor;
        }

        return divided;
    }

    private static BigInteger CeilingDivide(BigInteger numerator, BigInteger divisor) =>
        divisor <= BigInteger.One ? numerator : -FloorDivide(-numerator, divisor);

    private static BigInteger FloorDivide(BigInteger numerator, BigInteger positiveDivisor)
    {
        BigInteger quotient = BigInteger.DivRem(numerator, positiveDivisor, out BigInteger remainder);
        return remainder.Sign < 0 ? quotient - 1 : quotient;
    }

    private sealed class AtomCounts(int atoms)
    {
        private readonly long[] positive = new long[atoms];

        private readonly long[] negative = new long[atoms];

        private readonly long[] scaledPositive = new long[atoms];

        private readonly long[] scaledNegative = new long[atoms];

        public void Clear()
        {
            Array.Clear(positive);
            Array.Clear(negative);
            Array.Clear(scaledPositive);
            Array.Clear(scaledNegative);
        }

        public void Add(Constraint row, int change)
        {
            for (int i = 0; i < row.Atoms.Length; i++)
            {
                BigInteger coefficient = row.Coefficients[i];
                bool above = coefficient.Sign > 0;
                (above ? positive : negative)[row.Atoms[i]] += change;
                if (!coefficient.IsOne && coefficient != BigInteger.MinusOne)
                {
                    (above ? scaledPositive : scaledNegative)[row.Atoms[i]] += change;
                }
            }
        }

        public int Cheapest(int keep, bool exact)
        {
            int chosen = NoAtom;
            long cost = long.MaxValue;
            for (int atom = 0; atom < positive.Length; atom++)
            {
                if (atom == keep || positive[atom] + negative[atom] == 0 || (exact && scaledPositive[atom] > 0 && scaledNegative[atom] > 0))
                {
                    continue;
                }

                long product = positive[atom] * negative[atom];
                if (product < cost)
                {
                    cost = product;
                    chosen = atom;
                }
            }

            return chosen;
        }
    }

    private string Citations(IReadOnlyList<(Constraint Part, BigInteger Factor)> parts)
    {
        var words = new List<string>();
        foreach ((Constraint part, BigInteger factor) in parts)
        {
            if (part.Parts is null)
            {
                words.Add(CertificateWriter.Ref(part.Step) + " " + (part.Factor * factor).ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                words.Add(CertificateWriter.Ref(Emit(part)) + " " + factor.ToString(CultureInfo.InvariantCulture));
            }
        }

        return string.Join(' ', words);
    }

    private int Emit(Constraint constraint)
    {
        if (constraint.Emitted == 0)
        {
            string citations = Citations(constraint.Parts!);
            constraint.Emitted = writer.Add(Rule, citations, AsFormula(constraint));
        }

        return constraint.Emitted;
    }

    private int EmitFalse(Constraint constraint)
    {
        string citations = constraint.Parts is null
            ? CertificateWriter.Ref(constraint.Step) + " " + constraint.Factor.ToString(CultureInfo.InvariantCulture)
            : Citations(constraint.Parts);
        return writer.Add(Rule, citations, Formula.False);
    }

    private Formula AsFormula(Constraint constraint)
    {
        Term? sum = null;
        for (int i = constraint.Atoms.Length - 1; i >= 0; i--)
        {
            BigInteger coefficient = constraint.Coefficients[i];
            Term atom = atoms[names[constraint.Atoms[i]]];
            Term part = coefficient.IsOne ? atom : Term.Exact(TermKind.Multiply, Term.Number(coefficient), atom);
            sum = sum is null
                ? (constraint.Constant.IsZero ? part : Term.Exact(TermKind.Add, part, Term.Number(constraint.Constant)))
                : Term.Exact(TermKind.Add, part, sum);
        }

        return Formula.AtMost(sum ?? Term.Number(constraint.Constant), Term.Number(BigInteger.Zero));
    }
}
