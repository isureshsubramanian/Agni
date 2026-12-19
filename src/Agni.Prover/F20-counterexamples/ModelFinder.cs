using System.Numerics;

namespace Agni.Prover;

public sealed record Candidate(IReadOnlyDictionary<string, BigInteger> Numbers, IReadOnlyDictionary<string, bool> Truths)
{
    public IReadOnlyDictionary<string, Term> Atoms { get; init; } = new Dictionary<string, Term>(StringComparer.Ordinal);

    public BigInteger? Evaluate(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        switch (term.Kind)
        {
            case TermKind.Number:
                return term.Value;
            case TermKind.Apply when KnownBits.IsBitTerm(term) && Evaluate(term.Args[0]) is { } left && Evaluate(term.Args[1]) is { } right:
                return KnownBits.Bit(term.Head, left, right);
            case TermKind.Name or TermKind.Apply:
                return Numbers.TryGetValue(term.Text, out BigInteger found) ? found : null;
            default:
                break;
        }

        if (Evaluate(term.Args[0]) is not { } a || Evaluate(term.Args[1]) is not { } b)
        {
            return null;
        }

        return term.Kind switch
        {
            TermKind.Add => a + b,
            TermKind.Subtract => a - b,
            TermKind.Multiply => a * b,
            TermKind.Divide => b.IsZero ? null : BigInteger.Divide(a, b),
            _ => b.IsZero ? null : BigInteger.Remainder(a, b),
        };
    }
}

public sealed record CandidateSearch(Candidate? Found, string Reason);

public static class ModelFinder
{
    public const long DefaultWork = 400_000;

    public const int MostTries = 300;

    public const string NoValues = "no concrete inputs could be picked that meet every fact of the case the prover could not rule out";

    public const string TooMuchWork = "picking concrete inputs from the case the prover could not rule out took too much work";

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs) => Find(literals, inputs, DefaultWork);

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, long work)
    {
        ArgumentNullException.ThrowIfNull(literals);
        ArgumentNullException.ThrowIfNull(inputs);
        var search = new ModelSearch(literals, inputs, work);
        try
        {
            Dictionary<string, BigInteger>? values = search.Run();
            return values is null
                ? new CandidateSearch(null, NoValues)
                : new CandidateSearch(new Candidate(values, search.Truths) { Atoms = search.Atoms }, string.Empty);
        }
        catch (SearchTooLong)
        {
            return new CandidateSearch(null, TooMuchWork);
        }
    }
}

internal sealed class SearchTooLong : Exception
{
    public SearchTooLong()
    {
    }

    public SearchTooLong(string message)
        : base(message)
    {
    }

    public SearchTooLong(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

internal sealed class Row
{
    public Row(Dictionary<string, BigInteger> coefficients, BigInteger constant)
    {
        Coefficients = coefficients;
        Constant = constant;
    }

    public Dictionary<string, BigInteger> Coefficients { get; }

    public BigInteger Constant { get; }

    public string Key() => string.Join(";", Coefficients.OrderBy(static c => c.Key, StringComparer.Ordinal).Select(static c => c.Value + "*" + c.Key));
}

internal sealed class ModelSearch
{
    private const int MostRows = 4000;

    private readonly IReadOnlyList<Formula> literals;

    private readonly List<string> inputs;

    private readonly List<string> order;

    private readonly Dictionary<string, Term> atoms = new(StringComparer.Ordinal);

    private readonly List<Row> rows = [];

    private readonly long budget;

    private readonly Dictionary<string, bool> truths = new(StringComparer.Ordinal);

    private static readonly BigInteger[] BitValues =
    [
        BigInteger.MinusOne,
        BigInteger.One,
        new(-2),
        new(2),
        BigInteger.One << 62,
        -(BigInteger.One << 62) - 1,
        new(long.MaxValue),
        new(long.MinValue),
    ];

    private readonly bool bits;

    private long spent;

    private int tries;

    private bool nearby;

    public ModelSearch(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, long budget)
    {
        this.literals = literals;
        this.budget = budget;
        foreach (Formula literal in literals)
        {
            Read(literal);
        }

        var names = atoms.Values.Where(static a => a.Kind == TermKind.Name).Select(static a => a.Text).ToHashSet(StringComparer.Ordinal);
        this.inputs = [.. inputs.Where(names.Contains).Distinct(StringComparer.Ordinal)];
        var rest = new List<string>();
        foreach (Formula literal in literals)
        {
            foreach (string name in Logic.NamesOf(literal))
            {
                if (names.Contains(name) && !this.inputs.Contains(name, StringComparer.Ordinal) && !rest.Contains(name, StringComparer.Ordinal))
                {
                    rest.Add(name);
                }
            }
        }

        rest.AddRange(names.Where(n => !this.inputs.Contains(n, StringComparer.Ordinal) && !rest.Contains(n, StringComparer.Ordinal)).Order(StringComparer.Ordinal));
        bits = atoms.Values.Any(static a => Logic.SubTerms(a).Any(KnownBits.IsBitTerm));
        order = [.. this.inputs, .. rest, .. atoms.Values.Where(static a => a.Kind != TermKind.Name).Select(static a => a.Text).OrderBy(static t => t.Length).ThenBy(static t => t, StringComparer.Ordinal)];
    }

    public IReadOnlyDictionary<string, bool> Truths => truths;

    public IReadOnlyDictionary<string, Term> Atoms => atoms;

    public Dictionary<string, BigInteger>? Run()
    {
        if (Solve(new Dictionary<string, BigInteger>(StringComparer.Ordinal)) is { } direct)
        {
            return direct;
        }

        Dictionary<string, BigInteger>? found = Choose(0, new Dictionary<string, BigInteger>(StringComparer.Ordinal));
        if (found is null)
        {
            nearby = true;
            tries = 0;
            try
            {
                found = Choose(0, new Dictionary<string, BigInteger>(StringComparer.Ordinal));
            }
            catch (SearchTooLong)
            {
                found = null;
            }
        }

        return found is null ? null : Shrink(found);
    }

    private void Read(Formula literal)
    {
        switch (literal.Kind)
        {
            case FormulaKind.Name:
                truths[literal.Head] = true;
                return;
            case FormulaKind.Not when literal.A.Kind == FormulaKind.Name:
                truths[literal.A.Head] = false;
                return;
            default:
                break;
        }

        if (LinearForm.Literal(literal, atoms, null) is not { } linear)
        {
            return;
        }

        rows.Add(new Row(new Dictionary<string, BigInteger>(linear.Form.Coefficients, StringComparer.Ordinal), linear.Form.Constant));
        if (linear.Equality)
        {
            rows.Add(new Row(linear.Form.Coefficients.ToDictionary(static c => c.Key, static c => -c.Value, StringComparer.Ordinal), -linear.Form.Constant));
        }
    }

    private Dictionary<string, BigInteger>? Choose(int index, Dictionary<string, BigInteger> fixedValues)
    {
        if (index == inputs.Count)
        {
            return Solve(fixedValues);
        }

        string input = inputs[index];
        if (Bounds(Substitute(rows, fixedValues), input) is not { } bounds || Pick(bounds) is not { } first)
        {
            return null;
        }

        var candidates = new List<BigInteger> { first };
        foreach (BigInteger? edge in new[] { bounds.High, bounds.Low })
        {
            if (edge is { } value && !candidates.Contains(value))
            {
                candidates.Add(value);
            }
        }

        int plain = candidates.Count;
        if (nearby)
        {
            candidates.AddRange(new[] { first - 1, first + 1 }.Where(v => !candidates.Contains(v) && (bounds.Low is not { } low || low <= v) && (bounds.High is not { } high || v <= high)));
        }

        if (bits)
        {
            candidates.AddRange(BitValues.Where(v => !candidates.Contains(v) && (bounds.Low is not { } low || low <= v) && (bounds.High is not { } high || v <= high)));
        }

        for (int i = 0; i < candidates.Count; i++)
        {
            BigInteger candidate = candidates[i];
            if (i >= plain && tries >= ModelFinder.MostTries)
            {
                break;
            }

            if (++tries > ModelFinder.MostTries)
            {
                throw new SearchTooLong();
            }

            var next = new Dictionary<string, BigInteger>(fixedValues, StringComparer.Ordinal) { [input] = candidate };
            if (Choose(index + 1, next) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private Dictionary<string, BigInteger> Shrink(Dictionary<string, BigInteger> found)
    {
        Dictionary<string, BigInteger> best = found;
        foreach (string input in inputs)
        {
            var others = inputs.Where(i => !string.Equals(i, input, StringComparison.Ordinal)).ToDictionary(i => i, i => best[i], StringComparer.Ordinal);
            if (Bounds(Substitute(rows, others), input) is not { } bounds || Pick(bounds) is not { } target || target == best[input])
            {
                continue;
            }

            BigInteger failing = target;
            BigInteger working = best[input];
            Dictionary<string, BigInteger>? kept = Works(others, input, target);
            if (kept is not null)
            {
                best = kept;
                continue;
            }

            while (BigInteger.Abs(working - failing) > BigInteger.One)
            {
                BigInteger middle = failing + ((working - failing) / 2);
                if (Works(others, input, middle) is { } better)
                {
                    working = middle;
                    best = better;
                }
                else
                {
                    failing = middle;
                }
            }
        }

        return best;
    }

    private Dictionary<string, BigInteger>? Works(Dictionary<string, BigInteger> others, string input, BigInteger value) =>
        Solve(new Dictionary<string, BigInteger>(others, StringComparer.Ordinal) { [input] = value });

    private Dictionary<string, BigInteger>? Solve(Dictionary<string, BigInteger> fixedValues)
    {
        var values = new Dictionary<string, BigInteger>(fixedValues, StringComparer.Ordinal);
        foreach (string key in order)
        {
            if (values.ContainsKey(key))
            {
                continue;
            }

            if (atoms[key].Kind != TermKind.Name && Exact(atoms[key], values) is { } computed)
            {
                values[key] = computed;
                continue;
            }

            if (Bounds(Substitute(rows, values), key) is not { } bounds || Pick(bounds) is not { } chosen)
            {
                return null;
            }

            values[key] = chosen;
        }

        foreach (Row row in Substitute(rows, values))
        {
            if (row.Coefficients.Count > 0 || row.Constant.Sign > 0)
            {
                return null;
            }
        }

        foreach (Formula literal in literals)
        {
            if (Holds(literal, values) == false)
            {
                return null;
            }
        }

        return values;
    }

    private List<Row> Substitute(List<Row> source, Dictionary<string, BigInteger> values)
    {
        var known = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        foreach ((string key, Term atom) in atoms)
        {
            if (values.TryGetValue(key, out BigInteger value))
            {
                known[key] = value;
            }
            else if (atom.Kind != TermKind.Name && Exact(atom, values) is { } computed)
            {
                known[key] = computed;
            }
        }

        var result = new List<Row>(source.Count);
        foreach (Row row in source)
        {
            Spend(row.Coefficients.Count + 1);
            var coefficients = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
            BigInteger constant = row.Constant;
            foreach ((string key, BigInteger coefficient) in row.Coefficients)
            {
                if (known.TryGetValue(key, out BigInteger value))
                {
                    constant += coefficient * value;
                }
                else
                {
                    coefficients[key] = coefficient;
                }
            }

            result.Add(new Row(coefficients, constant));
        }

        return result;
    }

    private (BigInteger? Low, BigInteger? High)? Bounds(List<Row> source, string target)
    {
        List<Row> current = Connected(source, target);
        if (current.Any(static r => r.Coefficients.Count == 0 && r.Constant.Sign > 0))
        {
            return null;
        }

        while (true)
        {
            var others = current.SelectMany(static r => r.Coefficients.Keys).Where(k => !string.Equals(k, target, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal).ToList();
            if (others.Count == 0)
            {
                break;
            }

            string cheapest = others.OrderBy(v => Cost(current, v)).ThenBy(static v => v, StringComparer.Ordinal).First();
            if (Eliminate(current, cheapest) is not { } smaller)
            {
                return null;
            }

            current = smaller;
        }

        BigInteger? low = null;
        BigInteger? high = null;
        foreach (Row row in current)
        {
            if (!row.Coefficients.TryGetValue(target, out BigInteger coefficient))
            {
                continue;
            }

            BigInteger limit = -row.Constant;
            if (coefficient.Sign > 0)
            {
                BigInteger top = FloorDivide(limit, coefficient);
                high = high is { } h && h <= top ? h : top;
            }
            else
            {
                BigInteger bottom = CeilingDivide(limit, coefficient);
                low = low is { } l && l >= bottom ? l : bottom;
            }
        }

        if (low is { } a && high is { } b && a > b)
        {
            return null;
        }

        return (low, high);
    }

    private static List<Row> Connected(List<Row> source, string target)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { target };
        var chosen = new bool[source.Count];
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = 0; i < source.Count; i++)
            {
                if (!chosen[i] && source[i].Coefficients.Keys.Any(names.Contains))
                {
                    chosen[i] = true;
                    names.UnionWith(source[i].Coefficients.Keys);
                    grew = true;
                }
            }
        }

        var result = new List<Row>();
        for (int i = 0; i < source.Count; i++)
        {
            if (chosen[i] || source[i].Coefficients.Count == 0)
            {
                result.Add(source[i]);
            }
        }

        return result;
    }

    private static long Cost(List<Row> current, string variable)
    {
        long positive = current.Count(r => r.Coefficients.TryGetValue(variable, out BigInteger c) && c.Sign > 0);
        long negative = current.Count(r => r.Coefficients.TryGetValue(variable, out BigInteger c) && c.Sign < 0);
        return (positive * negative) - positive - negative;
    }

    private List<Row>? Eliminate(List<Row> current, string variable)
    {
        var positive = new List<Row>();
        var negative = new List<Row>();
        var kept = new Dictionary<string, Row>(StringComparer.Ordinal);
        foreach (Row row in current)
        {
            if (!row.Coefficients.TryGetValue(variable, out BigInteger c))
            {
                if (!Keep(kept, row))
                {
                    return null;
                }
            }
            else if (c.Sign > 0)
            {
                positive.Add(row);
            }
            else
            {
                negative.Add(row);
            }
        }

        foreach (Row up in positive)
        {
            foreach (Row down in negative)
            {
                BigInteger a = up.Coefficients[variable];
                BigInteger b = -down.Coefficients[variable];
                var sum = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
                foreach ((string key, BigInteger value) in up.Coefficients)
                {
                    sum[key] = value * b;
                }

                foreach ((string key, BigInteger value) in down.Coefficients)
                {
                    sum[key] = (sum.TryGetValue(key, out BigInteger existing) ? existing : BigInteger.Zero) + (value * a);
                }

                Spend(sum.Count + 1);
                if (!Keep(kept, Normal(sum, (up.Constant * b) + (down.Constant * a))))
                {
                    return null;
                }
            }
        }

        if (kept.Count > MostRows)
        {
            throw new SearchTooLong();
        }

        return [.. kept.Values];
    }

    private static bool Keep(Dictionary<string, Row> kept, Row row)
    {
        if (row.Coefficients.Count == 0)
        {
            return row.Constant.Sign <= 0;
        }

        string key = row.Key();
        if (!kept.TryGetValue(key, out Row? existing) || existing.Constant < row.Constant)
        {
            kept[key] = row;
        }

        return true;
    }

    private static Row Normal(Dictionary<string, BigInteger> sum, BigInteger constant)
    {
        foreach (string key in sum.Where(static c => c.Value.IsZero).Select(static c => c.Key).ToList())
        {
            sum.Remove(key);
        }

        BigInteger divisor = BigInteger.Zero;
        foreach (BigInteger value in sum.Values)
        {
            divisor = BigInteger.GreatestCommonDivisor(divisor, value);
        }

        if (divisor > BigInteger.One)
        {
            foreach (string key in sum.Keys.ToList())
            {
                sum[key] /= divisor;
            }

            constant = CeilingDivide(constant, divisor);
        }

        return new Row(sum, constant);
    }

    private void Spend(long units)
    {
        spent += units;
        if (spent > budget)
        {
            throw new SearchTooLong();
        }
    }

    private static BigInteger? Pick((BigInteger? Low, BigInteger? High) bounds)
    {
        if (bounds.Low is { } low && bounds.High is { } high && low > high)
        {
            return null;
        }

        if (bounds.Low is { } positive && positive.Sign > 0)
        {
            return positive;
        }

        return bounds.High is { } negative && negative.Sign < 0 ? negative : BigInteger.Zero;
    }

    private static BigInteger FloorDivide(BigInteger a, BigInteger b)
    {
        BigInteger quotient = BigInteger.DivRem(a, b, out BigInteger remainder);
        return !remainder.IsZero && (remainder.Sign < 0) != (b.Sign < 0) ? quotient - 1 : quotient;
    }

    private static BigInteger CeilingDivide(BigInteger a, BigInteger b)
    {
        BigInteger quotient = BigInteger.DivRem(a, b, out BigInteger remainder);
        return !remainder.IsZero && (remainder.Sign < 0) == (b.Sign < 0) ? quotient + 1 : quotient;
    }

    private bool? Holds(Formula formula, Dictionary<string, BigInteger> values)
    {
        switch (formula.Kind)
        {
            case FormulaKind.True:
                return true;
            case FormulaKind.False:
                return false;
            case FormulaKind.Name:
                return truths.TryGetValue(formula.Head, out bool truth) && truth;
            case FormulaKind.Not:
                return !Holds(formula.A, values);
            case FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below:
            {
                if (Exact(formula.Left, values) is not { } a || Exact(formula.Right, values) is not { } b)
                {
                    return null;
                }

                return formula.Kind switch
                {
                    FormulaKind.Equal => a == b,
                    FormulaKind.AtMost => a <= b,
                    _ => a < b,
                };
            }

            default:
                return null;
        }
    }

    private static BigInteger? Exact(Term term, Dictionary<string, BigInteger> values)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                return term.Value;
            case TermKind.Name:
                return values.TryGetValue(term.Text, out BigInteger value) ? value : null;
            case TermKind.Apply when KnownBits.IsBitTerm(term) && Exact(term.Args[0], values) is { } left && Exact(term.Args[1], values) is { } right:
                return KnownBits.Bit(term.Head, left, right);
            case TermKind.Apply:
                return values.TryGetValue(term.Text, out BigInteger held) ? held : null;
            default:
                break;
        }

        if (Exact(term.Args[0], values) is not { } a || Exact(term.Args[1], values) is not { } b)
        {
            return null;
        }

        return term.Kind switch
        {
            TermKind.Add => a + b,
            TermKind.Subtract => a - b,
            TermKind.Multiply => a * b,
            TermKind.Divide => b.IsZero ? null : BigInteger.Divide(a, b),
            _ => b.IsZero ? null : BigInteger.Remainder(a, b),
        };
    }
}
