using System.Globalization;
using System.Numerics;
using System.Text;
using Agni.Algebra;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private int? RefuteInteger(Branch branch)
    {
        if (Account is not { IntegerCuts: true } account)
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

    public static (LinearForm Form, bool Equality)? Literal(Formula fact, Dictionary<string, Term> atoms, IReadOnlySet<string>? products)
    {
        bool negated = fact.Kind == FormulaKind.Not;
        Formula atom = negated ? fact.A : fact;
        if (!(atom.Kind is FormulaKind.AtMost or FormulaKind.Below || (atom.Kind == FormulaKind.Equal && !negated)))
        {
            return null;
        }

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
    public Constraint(LinearForm form, int step, BigInteger factor)
    {
        Form = form;
        Step = step;
        Factor = factor;
    }

    public Constraint(LinearForm form, IReadOnlyList<(Constraint Part, BigInteger Factor)> parts)
    {
        Form = form;
        Parts = parts;
    }

    public LinearForm Form { get; }

    public int Step { get; }

    public BigInteger Factor { get; }

    public IReadOnlyList<(Constraint Part, BigInteger Factor)>? Parts { get; }

    public int Emitted { get; set; }

    public bool IsContradiction => !Form.HasAtoms && Form.Constant.Sign > 0;
}

internal sealed class Elimination
{
    private const int MaxConstraints = 4000;

    private readonly CertificateWriter writer;

    private const string Target = "#target";

    private readonly Dictionary<string, Term> atoms = new(StringComparer.Ordinal);

    private readonly IReadOnlySet<string> products;

    private readonly bool polynomial;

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
        List<Constraint> current = Constraints(literals);
        if (Eliminate(current, null) is { } found && found.Find(static c => c.IsContradiction) is { } contradiction)
        {
            return EmitFalse(contradiction);
        }

        exactFirst = OnlyScaled(current);
        return exactFirst && Eliminate(current, null) is { } again && again.Find(static c => c.IsContradiction) is { } second ? EmitFalse(second) : null;
    }

    public (BigInteger? Low, BigInteger? High) Range(IEnumerable<(int Step, Formula Fact)> literals, Term term)
    {
        if (LinearForm.Of(term, atoms, products) is not { } form)
        {
            return (null, null);
        }

        List<Constraint> current = Constraints(literals);
        LinearForm above = form.Scaled(BigInteger.One);
        above.Coefficients.Add(Target, BigInteger.MinusOne);
        current.Add(new Constraint(above, 0, BigInteger.One));
        current.Add(new Constraint(above.Scaled(BigInteger.MinusOne), 0, BigInteger.MinusOne));
        if (Eliminate(current, Target) is not { } left || left.Exists(static c => c.IsContradiction))
        {
            return (null, null);
        }

        BigInteger? low = null;
        BigInteger? high = null;
        foreach (Constraint constraint in left)
        {
            if (constraint.Form.Coefficients.Count != 1 || !constraint.Form.Coefficients.TryGetValue(Target, out BigInteger c))
            {
                continue;
            }

            if (c.Sign > 0)
            {
                BigInteger bound = FloorDivide(-constraint.Form.Constant, c);
                high = high is { } h && h <= bound ? h : bound;
            }
            else
            {
                BigInteger bound = -FloorDivide(-constraint.Form.Constant, -c);
                low = low is { } l && l >= bound ? l : bound;
            }
        }

        return (low, high);
    }

    private List<Constraint> Constraints(IEnumerable<(int Step, Formula Fact)> literals)
    {
        var current = new List<Constraint>();
        foreach ((int step, Formula fact) in literals)
        {
            if ((polynomial ? PolyForm.Literal(fact, atoms) : LinearForm.Literal(fact, atoms, products)) is not { } literal)
            {
                continue;
            }

            current.Add(Normalised(new Constraint(literal.Form, step, BigInteger.One)));
            if (literal.Equality)
            {
                current.Add(Normalised(new Constraint(literal.Form.Scaled(BigInteger.MinusOne), step, BigInteger.MinusOne)));
            }
        }

        return current;
    }

    private List<Constraint>? Eliminate(List<Constraint> current, string? keep)
    {
        while (true)
        {
            current = Strongest(current);
            if (current.Exists(static c => c.IsContradiction))
            {
                return current;
            }

            string? atom = Choose(current, keep);
            if (atom is null)
            {
                return keep is null ? null : current;
            }

            var next = new List<Constraint>();
            var positive = new List<Constraint>();
            var negative = new List<Constraint>();
            foreach (Constraint constraint in current)
            {
                if (!constraint.Form.Coefficients.TryGetValue(atom, out BigInteger coefficient))
                {
                    next.Add(constraint);
                }
                else if (coefficient.Sign > 0)
                {
                    positive.Add(constraint);
                }
                else
                {
                    negative.Add(constraint);
                }
            }

            foreach (Constraint up in positive)
            {
                foreach (Constraint down in negative)
                {
                    writer.Spend(1 + up.Form.Coefficients.Count + down.Form.Coefficients.Count);
                    BigInteger p = up.Form.Coefficients[atom];
                    BigInteger n = -down.Form.Coefficients[atom];
                    BigInteger divisor = BigInteger.GreatestCommonDivisor(p, n);
                    BigInteger upFactor = n / divisor;
                    BigInteger downFactor = p / divisor;
                    LinearForm sum = up.Form.Scaled(upFactor);
                    sum.Add(down.Form, downFactor);
                    if (!sum.HasAtoms && sum.Constant.Sign <= 0)
                    {
                        continue;
                    }

                    next.Add(Combined(sum, [(up, upFactor), (down, downFactor)]));
                }
            }

            if (next.Count > MaxConstraints)
            {
                throw new OutOfBudget("the whole-number search grew beyond " + MaxConstraints.ToString(CultureInfo.InvariantCulture) + " facts");
            }

            current = next;
        }
    }

    private static List<Constraint> Strongest(List<Constraint> constraints)
    {
        var best = new Dictionary<string, Constraint>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (Constraint constraint in constraints)
        {
            if (!constraint.Form.HasAtoms && constraint.Form.Constant.Sign <= 0)
            {
                continue;
            }

            string key = constraint.Form.Key();
            if (!best.TryGetValue(key, out Constraint? existing))
            {
                best.Add(key, constraint);
                order.Add(key);
            }
            else if (constraint.Form.Constant > existing.Form.Constant)
            {
                best[key] = constraint;
            }
        }

        return [.. order.Select(k => best[k])];
    }

    private bool exactFirst;

    private static bool OnlyScaled(List<Constraint> constraints)
    {
        var unit = new HashSet<string>(StringComparer.Ordinal);
        var scaled = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string atom, BigInteger coefficient) in constraints.SelectMany(static c => c.Form.Coefficients))
        {
            (BigInteger.Abs(coefficient).IsOne ? unit : scaled).Add(atom);
        }

        return scaled.Except(unit).Any();
    }

    private string? Choose(List<Constraint> constraints, string? keep) =>
        exactFirst ? Choose(constraints, keep, exact: true) ?? Choose(constraints, keep, exact: false) : Choose(constraints, keep, exact: false);

    private static string? Choose(List<Constraint> constraints, string? keep, bool exact)
    {
        var inexact = new HashSet<string>(StringComparer.Ordinal);
        if (exact)
        {
            var above = new HashSet<string>(StringComparer.Ordinal);
            var below = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string atom, BigInteger coefficient) in constraints.SelectMany(static c => c.Form.Coefficients))
            {
                if (!BigInteger.Abs(coefficient).IsOne)
                {
                    (coefficient.Sign > 0 ? above : below).Add(atom);
                }
            }

            inexact.UnionWith(above.Intersect(below));
        }

        var positive = new Dictionary<string, long>(StringComparer.Ordinal);
        var negative = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (Constraint constraint in constraints)
        {
            foreach ((string atom, BigInteger coefficient) in constraint.Form.Coefficients)
            {
                Dictionary<string, long> side = coefficient.Sign > 0 ? positive : negative;
                side[atom] = side.GetValueOrDefault(atom) + 1;
                (coefficient.Sign > 0 ? negative : positive).TryAdd(atom, 0);
            }
        }

        string? chosen = null;
        long cost = long.MaxValue;
        foreach (string atom in positive.Keys.Order(StringComparer.Ordinal))
        {
            if (string.Equals(atom, keep, StringComparison.Ordinal) || inexact.Contains(atom))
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

    private static Constraint Normalised(Constraint constraint)
    {
        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in constraint.Form.Coefficients.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
        }

        return divisor <= BigInteger.One ? constraint : Combined(constraint.Form, [(constraint, BigInteger.One)]);
    }

    private static Constraint Combined(LinearForm sum, IReadOnlyList<(Constraint Part, BigInteger Factor)> parts)
    {
        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger coefficient in sum.Coefficients.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, coefficient);
        }

        if (divisor.IsZero)
        {
            divisor = BigInteger.One;
        }

        var normal = new LinearForm();
        foreach ((string atom, BigInteger coefficient) in sum.Coefficients)
        {
            normal.Coefficients.Add(atom, coefficient / divisor);
        }

        normal.Constant = -FloorDivide(-sum.Constant, divisor);
        return new Constraint(normal, parts);
    }

    private static BigInteger FloorDivide(BigInteger numerator, BigInteger positiveDivisor)
    {
        BigInteger quotient = BigInteger.DivRem(numerator, positiveDivisor, out BigInteger remainder);
        return remainder.Sign < 0 ? quotient - 1 : quotient;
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
            constraint.Emitted = writer.Add(Rule, citations, AsFormula(constraint.Form));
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

    private Formula AsFormula(LinearForm form)
    {
        Term? sum = null;
        foreach ((string atom, BigInteger coefficient) in form.Coefficients.Reverse())
        {
            Term part = coefficient.IsOne ? atoms[atom] : Term.Exact(TermKind.Multiply, Term.Number(coefficient), atoms[atom]);
            sum = sum is null
                ? (form.Constant.IsZero ? part : Term.Exact(TermKind.Add, part, Term.Number(form.Constant)))
                : Term.Exact(TermKind.Add, part, sum);
        }

        return Formula.AtMost(sum ?? Term.Number(form.Constant), Term.Number(BigInteger.Zero));
    }
}
