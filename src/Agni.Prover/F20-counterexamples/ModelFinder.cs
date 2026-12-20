using System.Numerics;

namespace Agni.Prover;

public sealed record Candidate(IReadOnlyDictionary<string, BigInteger> Numbers, IReadOnlyDictionary<string, bool> Truths)
{
    public static Candidate None { get; } = new(new Dictionary<string, BigInteger>(StringComparer.Ordinal), new Dictionary<string, bool>(StringComparer.Ordinal));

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

    public IReadOnlyList<int>? CodePoints(string code, int most)
    {
        ArgumentNullException.ThrowIfNull(code);
        Term text = Term.Name(code);
        if (Evaluate(Term.Apply(TextLength, [text])) is not { } length || length.Sign < 0 || length > most)
        {
            return null;
        }

        var points = new List<int>((int)length);
        for (int i = 0; i < (int)length; i++)
        {
            BigInteger? point = Evaluate(Term.Apply(TextAt, [text, Term.Number(i)]));
            points.Add(point is { } p && SearchValues.IsScalar(p) ? (int)p : 'a');
        }

        return points;
    }

    private const string TextLength = "tlen";

    private const string TextAt = "tat";
}

public sealed record CandidateSearch(Candidate? Found, string Reason);

public static class SearchValues
{
    public static IReadOnlyList<long> Integers { get; } = [0, 1, -1, 2, -2, long.MaxValue, long.MinValue];

    public static IReadOnlyList<double> Floats { get; } =
    [
        0.0, -0.0, 1.0, -1.0, 2.0, -2.0, 0.5, -0.5, 1024.0, -1024.0,
        2147483648.0, -2147483648.0, 4294967296.0, -4294967296.0,
        4503599627370496.0, -4503599627370496.0, 9007199254740992.0, -9007199254740992.0,
        4611686018427387904.0, -4611686018427387904.0, 9223372036854774784.0, -9223372036854774784.0,
        9223372036854775808.0, -9223372036854775808.0, 18446744073709551616.0, -18446744073709551616.0,
        double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue,
        double.PositiveInfinity, double.NegativeInfinity, BitConverter.Int64BitsToDouble(0x7FF8000000000000),
    ];

    public static int[] FloatRanks(Candidate candidate, IReadOnlyList<string> floats)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(floats);
        var ranks = new int[floats.Count];
        for (int i = 0; i < floats.Count; i++)
        {
            ranks[i] = Floats.Count;
            if (candidate.Numbers.TryGetValue(floats[i], out BigInteger pattern) && pattern >= long.MinValue && pattern <= long.MaxValue)
            {
                long bits = (long)pattern;
                for (int k = 0; k < Floats.Count; k++)
                {
                    if (BitConverter.DoubleToInt64Bits(Floats[k]) == bits)
                    {
                        ranks[i] = k;
                        break;
                    }
                }
            }
        }

        return ranks;
    }

    public static IReadOnlyList<double> FloatsWith(IEnumerable<double> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var known = new HashSet<long>(Floats.Select(BitConverter.DoubleToInt64Bits));
        var extra = new List<double>();
        foreach (double value in written.Where(double.IsFinite).SelectMany(static w => new[] { w, Math.BitDecrement(w), Math.BitIncrement(w) }))
        {
            if (double.IsFinite(value) && known.Add(BitConverter.DoubleToInt64Bits(value)))
            {
                extra.Add(value);
            }
        }

        extra.Sort(static (a, b) => Math.Abs(a) != Math.Abs(b) ? Math.Abs(a).CompareTo(Math.Abs(b)) : double.IsNegative(a).CompareTo(double.IsNegative(b)));
        return [.. Floats.Where(double.IsFinite), .. extra, .. Floats.Where(static f => !double.IsFinite(f))];
    }

    public static IReadOnlyList<string> Texts(IEnumerable<string> written)
    {
        ArgumentNullException.ThrowIfNull(written);
        var all = new HashSet<string>(StringComparer.Ordinal) { string.Empty, "a", "b", "z", " ", "0", "A", "\u00E9", "\U0001F600", "aa", "ab", "ba", "abc" };
        all.UnionWith(written.Where(static w => IsWhole(w) && CodePointCount(w) <= MostWrittenLength));
        return [.. all.OrderBy(CodePointCount).ThenBy(static w => w, TextOrder.Instance)];
    }

    public static bool IsScalar(BigInteger point) => point.Sign >= 0 && point <= 0x10FFFF && (point < 0xD800 || point > 0xDFFF);

    public static string? TextOf(IReadOnlyList<int> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var text = new System.Text.StringBuilder(points.Count);
        foreach (int point in points)
        {
            if (!IsScalar(point))
            {
                return null;
            }

            text.Append(char.ConvertFromUtf32(point));
        }

        return text.ToString();
    }

    private const int MostWrittenLength = 16;

    private static bool IsWhole(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static int CodePointCount(string text)
    {
        int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }

            count++;
        }

        return count;
    }

    private sealed class TextOrder : IComparer<string>
    {
        public static TextOrder Instance { get; } = new();

        public int Compare(string? x, string? y)
        {
            string a = x ?? string.Empty;
            string b = y ?? string.Empty;
            int[] left = [.. a.EnumerateRunes().Select(static r => r.Value)];
            int[] right = [.. b.EnumerateRunes().Select(static r => r.Value)];
            for (int i = 0; i < left.Length && i < right.Length; i++)
            {
                int order = Key(left[i]).CompareTo(Key(right[i]));
                if (order != 0)
                {
                    return order;
                }
            }

            return left.Length.CompareTo(right.Length);
        }

        private static long Key(int point) => point is >= 'a' and <= 'z' ? point : point + 0x200000L;
    }
}

public static class ModelFinder
{
    public const long DefaultWork = 400_000;

    public const int MostTries = 300;

    public const string NoValues = "no concrete inputs could be picked that meet every fact of the case the prover could not rule out";

    public const string TooMuchWork = "picking concrete inputs from the case the prover could not rule out took too much work";

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs) => Find(literals, inputs, DefaultWork);

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, long work) => Find(literals, inputs, [], work);

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, IReadOnlyList<string> floats) =>
        Find(literals, inputs, floats, DefaultWork);

    public static CandidateSearch Find(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, IReadOnlyList<string> floats, long work)
    {
        ArgumentNullException.ThrowIfNull(literals);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(floats);
        var search = new ModelSearch(literals, inputs, work);
        Dictionary<string, BigInteger>? values;
        bool tooLong = false;
        try
        {
            values = search.Run();
        }
        catch (SearchTooLong)
        {
            values = null;
            tooLong = true;
        }

        if (floats.Count > 0 && search.FloatSearch(floats, work) is { } decimals)
        {
            values = decimals;
        }

        return values is not null
            ? new CandidateSearch(new Candidate(values, search.Truths) { Atoms = search.Atoms }, string.Empty)
            : new CandidateSearch(null, tooLong ? TooMuchWork : NoValues);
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

    private const int MostFloatTuples = 512;

    private long spent;

    private long limit;

    private bool decimals;

    private int tries;

    private bool nearby;

    public ModelSearch(IReadOnlyList<Formula> literals, IReadOnlyList<string> inputs, long budget)
    {
        this.literals = literals;
        this.budget = budget;
        limit = budget;
        foreach (Formula literal in literals)
        {
            Read(literal);
        }

        var names = atoms.Values.Where(static a => a.Kind == TermKind.Name).Select(static a => a.Text).ToHashSet(StringComparer.Ordinal);
        this.inputs = [.. inputs.Where(i => names.Contains(i) || (atoms.TryGetValue(i, out Term? atom) && atom.Kind == TermKind.Apply && !KnownBits.IsBitTerm(atom))).Distinct(StringComparer.Ordinal)];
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

    public Dictionary<string, BigInteger>? FloatSearch(IReadOnlyList<string> floats, long work)
    {
        string[] names = [.. floats.Where(atoms.ContainsKey)];
        if (names.Length == 0)
        {
            return null;
        }

        spent = 0;
        limit = work;
        decimals = true;
        try
        {
            long[] patterns = [.. SearchValues.Floats.Select(BitConverter.DoubleToInt64Bits)];
            int tried = 0;
            foreach (int[] ranks in RankOrder.Tuples([.. names.Select(_ => patterns.Length)]))
            {
                if (++tried > MostFloatTuples)
                {
                    return null;
                }

                var fixedValues = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
                for (int i = 0; i < names.Length; i++)
                {
                    fixedValues[names[i]] = patterns[ranks[i]];
                }

                if (Solve(fixedValues) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
        catch (SearchTooLong)
        {
            return null;
        }
        finally
        {
            decimals = false;
            limit = budget;
        }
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
        if (spent > limit)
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

    private BigInteger? Exact(Term term, Dictionary<string, BigInteger> values)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                return term.Value;
            case TermKind.Name:
                return values.TryGetValue(term.Text, out BigInteger value) ? value : null;
            case TermKind.Apply when KnownBits.IsBitTerm(term) && Exact(term.Args[0], values) is { } left && Exact(term.Args[1], values) is { } right:
                return KnownBits.Bit(term.Head, left, right);
            case TermKind.Apply when decimals && FloatEvaluation.IsHead(term.Head):
                return FloatEvaluation.Evaluate(term.Head, [.. term.Args.Select(a => Exact(a, values))]);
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

public static class RankOrder
{
    public static IEnumerable<int[]> Tuples(int[] sizes)
    {
        int most = sizes.Sum(static s => s - 1);
        if (sizes.Any(static s => s <= 0))
        {
            yield break;
        }

        for (int sum = 0; sum <= most; sum++)
        {
            foreach (int[] tuple in WithSum(sizes, 0, sum, new int[sizes.Length]))
            {
                yield return tuple;
            }
        }
    }

    private static IEnumerable<int[]> WithSum(int[] sizes, int at, int sum, int[] current)
    {
        if (at == sizes.Length - 1)
        {
            if (sum < sizes[at])
            {
                current[at] = sum;
                yield return [.. current];
            }

            yield break;
        }

        int rest = 0;
        for (int i = at + 1; i < sizes.Length; i++)
        {
            rest += sizes[i] - 1;
        }

        for (int value = Math.Max(0, sum - rest); value <= Math.Min(sum, sizes[at] - 1); value++)
        {
            current[at] = value;
            foreach (int[] tuple in WithSum(sizes, at + 1, sum - value, current))
            {
                yield return tuple;
            }
        }
    }
}

internal static class FloatEvaluation
{
    private static readonly BigInteger InfinityUnits = BigInteger.One << 2098;

    public static bool IsHead(string head) => head is "fval" or "fadd" or "fsub" or "fmul" or "fdiv" or "frem" or "ffrom" or "fto";

    public static BigInteger? Evaluate(string head, BigInteger?[] args)
    {
        if (args.Any(static a => a is null))
        {
            return null;
        }

        if (head == "ffrom")
        {
            return args.Length == 1 && Fits(args[0]!.Value) ? Bits((double)(long)args[0]!.Value) : null;
        }

        double[] values = new double[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            if (!Fits(args[i]!.Value))
            {
                return null;
            }

            values[i] = BitConverter.Int64BitsToDouble((long)args[i]!.Value);
        }

        return (head, values.Length) switch
        {
            ("fval", 1) => Units(values[0]),
            ("fto", 1) => Whole(values[0]),
            ("fadd", 2) => Bits(values[0] + values[1]),
            ("fsub", 2) => Bits(values[0] - values[1]),
            ("fmul", 2) => Bits(values[0] * values[1]),
            ("fdiv", 2) => Bits(values[0] / values[1]),
            ("frem", 2) => Bits(values[0] % values[1]),
            _ => null,
        };
    }

    private static bool Fits(BigInteger value) => value >= long.MinValue && value <= long.MaxValue;

    private static BigInteger Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    private static BigInteger? Whole(double value)
    {
        double nearest = Math.Round(value, MidpointRounding.AwayFromZero);
        return double.IsNaN(nearest) || nearest < -9223372036854775808.0 || nearest >= 9223372036854775808.0 ? null : (BigInteger)(long)nearest;
    }

    private static BigInteger Units(double value)
    {
        if (double.IsNaN(value))
        {
            return BigInteger.Zero;
        }

        if (double.IsInfinity(value))
        {
            return value > 0 ? InfinityUnits : -InfinityUnits;
        }

        ulong raw = BitConverter.DoubleToUInt64Bits(value);
        int exponent = (int)((raw >> 52) & 0x7FF);
        BigInteger fraction = raw & ((1UL << 52) - 1);
        BigInteger magnitude = exponent == 0 ? fraction : ((BigInteger.One << 52) + fraction) << (exponent - 1);
        return (raw >> 63) == 1 ? -magnitude : magnitude;
    }
}
