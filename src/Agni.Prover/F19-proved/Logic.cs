using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

public enum TermKind
{
    Number,
    Name,
    Add,
    Subtract,
    Multiply,
    Apply,
    Divide,
    Remainder,
}

public sealed class Term : IEquatable<Term>
{
    private Term(TermKind kind, string head, BigInteger value, IReadOnlyList<Term> args, string text)
    {
        Kind = kind;
        Head = head;
        Value = value;
        Args = args;
        Text = text;
    }

    public TermKind Kind { get; }

    public string Head { get; }

    public BigInteger Value { get; }

    public IReadOnlyList<Term> Args { get; }

    public string Text { get; }

    public bool IsNumber => Kind == TermKind.Number;

    public static Term Number(BigInteger value) =>
        new(TermKind.Number, string.Empty, value, [], value.ToString(CultureInfo.InvariantCulture));

    public static Term Name(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new(TermKind.Name, name, BigInteger.Zero, [], name);
    }

    public static Term Add(Term a, Term b)
    {
        if (a.IsNumber && b.IsNumber)
        {
            return Number(a.Value + b.Value);
        }

        if (a.IsNumber && a.Value.IsZero)
        {
            return b;
        }

        return b.IsNumber && b.Value.IsZero ? a : Binary(TermKind.Add, "+", a, b);
    }

    public static Term Subtract(Term a, Term b)
    {
        if (a.IsNumber && b.IsNumber)
        {
            return Number(a.Value - b.Value);
        }

        return b.IsNumber && b.Value.IsZero ? a : Binary(TermKind.Subtract, "-", a, b);
    }

    public static Term Multiply(Term a, Term b)
    {
        if (a.IsNumber && b.IsNumber)
        {
            return Number(a.Value * b.Value);
        }

        if (a.IsNumber || b.IsNumber)
        {
            Term constant = a.IsNumber ? a : b;
            Term other = a.IsNumber ? b : a;
            if (constant.Value.IsOne)
            {
                return other;
            }

            return Binary(TermKind.Multiply, "*", constant, other);
        }

        return Binary(TermKind.Multiply, "*", a, b);
    }

    public static Term Divide(Term a, Term b) => Binary(TermKind.Divide, "/", a, b);

    public static Term Exact(TermKind kind, Term a, Term b) => kind switch
    {
        TermKind.Add => Binary(kind, "+", a, b),
        TermKind.Subtract => Binary(kind, "-", a, b),
        TermKind.Multiply => Binary(kind, "*", a, b),
        TermKind.Divide => Binary(kind, "/", a, b),
        TermKind.Remainder => Binary(kind, "%", a, b),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "Only the two-argument operations can be built exactly."),
    };

    public static Term Remainder(Term a, Term b) => Binary(TermKind.Remainder, "%", a, b);

    public static Term Apply(string name, IReadOnlyList<Term> args)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            throw new ArgumentException("A function needs at least one argument.", nameof(args));
        }

        return new(TermKind.Apply, name, BigInteger.Zero, [.. args], "(" + name + " " + string.Join(' ', args.Select(static a => a.Text)) + ")");
    }

    private static Term Binary(TermKind kind, string symbol, Term a, Term b) =>
        new(kind, symbol, BigInteger.Zero, [a, b], "(" + symbol + " " + a.Text + " " + b.Text + ")");

    public bool Equals(Term? other) => other is not null && string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as Term);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Text);

    public override string ToString() => Text;
}

public enum FormulaKind
{
    True,
    False,
    Name,
    Not,
    And,
    Or,
    Implies,
    Equal,
    AtMost,
    Below,
    Forall,
    Exists,
}

public sealed class Formula : IEquatable<Formula>
{
    private int hash;

    private Formula(FormulaKind kind, string head, IReadOnlyList<Formula> parts, IReadOnlyList<Term> terms, string text)
    {
        Kind = kind;
        Head = head;
        Parts = parts;
        Terms = terms;
        Text = text;
    }

    public static Formula True { get; } = new(FormulaKind.True, string.Empty, [], [], "true");

    public static Formula False { get; } = new(FormulaKind.False, string.Empty, [], [], "false");

    public FormulaKind Kind { get; }

    public string Head { get; }

    public IReadOnlyList<Formula> Parts { get; }

    public IReadOnlyList<Term> Terms { get; }

    public string Text { get; }

    public Formula A => Parts[0];

    public Formula B => Parts[1];

    public Term Left => Terms[0];

    public Term Right => Terms[1];

    public static Formula Name(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new(FormulaKind.Name, name, [], [], name);
    }

    public static Formula Not(Formula a) => Connective(FormulaKind.Not, "not", [a]);

    public static Formula Negate(Formula a)
    {
        ArgumentNullException.ThrowIfNull(a);
        return a.Kind switch
        {
            FormulaKind.True => False,
            FormulaKind.False => True,
            _ => Not(a),
        };
    }

    public static Formula And(Formula a, Formula b) => Connective(FormulaKind.And, "and", [a, b]);

    public static Formula Or(Formula a, Formula b) => Connective(FormulaKind.Or, "or", [a, b]);

    public static Formula Implies(Formula a, Formula b) => Connective(FormulaKind.Implies, "implies", [a, b]);

    public static Formula Both(Formula a, Formula b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Kind == FormulaKind.True || b.Kind == FormulaKind.False)
        {
            return b;
        }

        return b.Kind == FormulaKind.True || a.Kind == FormulaKind.False ? a : And(a, b);
    }

    public static Formula Either(Formula a, Formula b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Kind == FormulaKind.False || b.Kind == FormulaKind.True)
        {
            return b;
        }

        return b.Kind == FormulaKind.False || a.Kind == FormulaKind.True ? a : Or(a, b);
    }

    public static Formula IfThen(Formula a, Formula b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Kind == FormulaKind.True)
        {
            return b;
        }

        return a.Kind == FormulaKind.False || b.Kind == FormulaKind.True ? True : Implies(a, b);
    }

    public static Formula Same(Formula a, Formula b) => Both(IfThen(a, b), IfThen(b, a));

    public static Formula AllOf(IEnumerable<Formula> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        Formula result = True;
        foreach (Formula part in parts.Reverse())
        {
            result = Both(part, result);
        }

        return result;
    }

    public static Formula Forall(string name, Formula body) => Binder(FormulaKind.Forall, "forall", name, body);

    public static Formula Exists(string name, Formula body) => Binder(FormulaKind.Exists, "exists", name, body);

    private static Formula Binder(FormulaKind kind, string word, string name, Formula body)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(body);
        return new(kind, name, [body], [], "(" + word + " " + name + " " + body.Text + ")");
    }

    public bool IsQuantifier => Kind is FormulaKind.Forall or FormulaKind.Exists;

    public static Formula Equal(Term a, Term b) => Comparison(FormulaKind.Equal, "=", a, b);

    public static Formula AtMost(Term a, Term b) => Comparison(FormulaKind.AtMost, "<=", a, b);

    public static Formula Below(Term a, Term b) => Comparison(FormulaKind.Below, "<", a, b);

    private static Formula Connective(FormulaKind kind, string head, IReadOnlyList<Formula> parts) =>
        new(kind, head, parts, [], "(" + head + " " + string.Join(' ', parts.Select(static p => p.Text)) + ")");

    private static Formula Comparison(FormulaKind kind, string head, Term a, Term b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return new(kind, head, [], [a, b], "(" + head + " " + a.Text + " " + b.Text + ")");
    }

    public bool Equals(Formula? other) => other is not null && string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as Formula);

    public override int GetHashCode()
    {
        if (hash == 0)
        {
            hash = StringComparer.Ordinal.GetHashCode(Text);
        }

        return hash;
    }

    public override string ToString() => Text;
}

public static class Logic
{
    public static bool IsProduct(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term.Kind == TermKind.Multiply && !term.Args[0].IsNumber && !term.Args[1].IsNumber;
    }

    public static BigInteger? Value(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.Kind == TermKind.Number)
        {
            return term.Value;
        }

        if (term.Args.Count != 2 || Value(term.Args[0]) is not { } a || Value(term.Args[1]) is not { } b)
        {
            return null;
        }

        return term.Kind switch
        {
            TermKind.Add => a + b,
            TermKind.Subtract => a - b,
            TermKind.Multiply => a * b,
            TermKind.Divide when !b.IsZero => BigInteger.Divide(a, b),
            TermKind.Remainder when !b.IsZero => BigInteger.Remainder(a, b),
            _ => null,
        };
    }

    public static bool? Value(Formula formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        switch (formula.Kind)
        {
            case FormulaKind.True:
                return true;
            case FormulaKind.False:
                return false;
            case FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below:
            {
                if (Value(formula.Left) is not { } a || Value(formula.Right) is not { } b)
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

            case FormulaKind.Not:
                return !Value(formula.A);
            case FormulaKind.And or FormulaKind.Or or FormulaKind.Implies:
            {
                bool? a = Value(formula.A);
                bool? b = Value(formula.B);
                if (a is null || b is null)
                {
                    return null;
                }

                return formula.Kind switch
                {
                    FormulaKind.And => a.Value && b.Value,
                    FormulaKind.Or => a.Value || b.Value,
                    _ => !a.Value || b.Value,
                };
            }

            default:
                return null;
        }
    }

    public static IEnumerable<Term> SubTerms(Term term)
    {
        ArgumentNullException.ThrowIfNull(term);
        var pending = new Stack<Term>();
        pending.Push(term);
        while (pending.TryPop(out Term? next))
        {
            yield return next;
            for (int i = next.Args.Count - 1; i >= 0; i--)
            {
                pending.Push(next.Args[i]);
            }
        }
    }

    public static IEnumerable<Term> TermsOf(Formula formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        var pending = new Stack<Formula>();
        pending.Push(formula);
        while (pending.TryPop(out Formula? next))
        {
            foreach (Term term in next.Terms)
            {
                foreach (Term inner in SubTerms(term))
                {
                    yield return inner;
                }
            }

            for (int i = next.Parts.Count - 1; i >= 0; i--)
            {
                pending.Push(next.Parts[i]);
            }
        }
    }

    public static IEnumerable<string> NamesOf(Formula formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        if (formula.Kind == FormulaKind.Name)
        {
            yield return formula.Head;
        }

        foreach (Term term in formula.Terms.SelectMany(SubTerms))
        {
            if (term.Kind == TermKind.Name)
            {
                yield return term.Text;
            }
        }

        foreach (Formula part in formula.Parts)
        {
            foreach (string name in NamesOf(part))
            {
                yield return name;
            }
        }
    }
}
