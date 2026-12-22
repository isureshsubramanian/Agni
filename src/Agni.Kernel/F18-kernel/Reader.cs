using System.Globalization;
using System.Numerics;

namespace Agni.Kernel;

internal sealed class Reader
{
    private const string Open = "(";

    private const string Close = ")";

    private const string Colon = ":";

    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "true", "false", "not", "and", "or", "implies", "forall", "exists",
        "hyp", "goal", "assume", "close", "contra", "notnot", "inst", "witness",
        "alpha", "refl", "subst", "neq", "lin", "agni", "div", "mulbound", "divbound",
        "plin", "mul", "sq", "divt", "bits", "mask", "field", "shift", "eval", "cases",
        "band", "bor", "bxor", "shl", "shr",
        "fkind", "fspecial", "fround", "fnear", "fmono", "fconv",
        "tbasic", "tjoin", "tpart", "tchar", "text", "tord", "ttrans",
    };

    private static readonly Dictionary<string, int> Primitives = new(StringComparer.Ordinal)
    {
        ["fadd"] = 2, ["fsub"] = 2, ["fmul"] = 2, ["fdiv"] = 2, ["frem"] = 2, ["ffrom"] = 1, ["fto"] = 1, ["fval"] = 1,
        ["tlen"] = 1, ["tat"] = 2, ["tcat"] = 2, ["tsub"] = 3, ["tone"] = 1, ["tcmp"] = 2,
    };

    private static readonly Node[] None = [];

    private readonly Dictionary<string, string> roles;

    private readonly List<string> words = [];

    private readonly Dictionary<string, Node> interned = new(StringComparer.Ordinal);

    private int at;

    public Reader(Dictionary<string, string> roles)
    {
        this.roles = roles;
    }

    public void Load(string line)
    {
        if (line.Length > ProofKernel.MaxLineChars)
        {
            throw new Refusal($"a line may hold at most {ProofKernel.MaxLineChars} characters");
        }

        words.Clear();
        at = 0;
        int start = -1;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c is < ' ' or > '~')
            {
                throw new Refusal(string.Create(CultureInfo.InvariantCulture, $"character U+{(int)c:X4} at column {i + 1} is not allowed; only printable ASCII and spaces may appear"));
            }
            string? punctuation = c switch
            {
                '(' => Open,
                ')' => Close,
                ':' => Colon,
                _ => null,
            };
            if (c == ' ' || punctuation is not null)
            {
                if (start >= 0)
                {
                    words.Add(line[start..i]);
                    start = -1;
                }

                if (punctuation is not null)
                {
                    words.Add(punctuation);
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }

        if (start >= 0)
        {
            words.Add(line[start..]);
        }
    }

    public bool AtEnd => at >= words.Count;

    public bool NextIs(string word) => !AtEnd && string.Equals(words[at], word, StringComparison.Ordinal);

    public string Next(string wanted)
    {
        if (AtEnd)
        {
            throw new Refusal($"the line ends where {wanted} was expected");
        }

        return words[at++];
    }

    public void Expect(string word, string wanted)
    {
        string got = Next(wanted);
        if (!string.Equals(got, word, StringComparison.Ordinal))
        {
            throw new Refusal($"expected {wanted} but found '{got}'");
        }
    }

    public void ExpectEnd(string what)
    {
        if (!AtEnd)
        {
            throw new Refusal($"unexpected '{words[at]}' after {what}");
        }
    }

    public Node Conclusion()
    {
        Expect(Colon, "':' before the step's result");
        Node result = Formula(0);
        ExpectEnd("the step's result");
        return result;
    }

    public Node Whole(string what)
    {
        Node result = Formula(0);
        ExpectEnd(what);
        return result;
    }

    public int Ref(int step)
    {
        string word = Next("a step reference such as #3");
        Refusal.Unless(
            word.Length is >= 2 and <= 10 && word[0] == '#' && word[1] != '0' && word[1..].All(char.IsAsciiDigit),
            $"'{word}' is not a step reference; write # followed by a step number, for example #3");
        int cited = int.Parse(word.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
        Refusal.Unless(cited < step, $"step {step} cites step {cited}; a step may cite only earlier steps");
        return cited;
    }

    public BigInteger Integer(string wanted)
    {
        string word = Next(wanted);
        Refusal.Unless(IsInteger(word), $"'{word}' is not {wanted}");
        return BigInteger.Parse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public string FreshName()
    {
        string word = Next("a new name");
        Refusal.Unless(IsName(word), $"'{word}' is not a name");
        Refusal.Unless(!roles.ContainsKey(word), $"'{word}' is not new: it already appears in the goal, an assumption or an earlier step");
        Use(word, "T0");
        return word;
    }

    public Node Formula(int depth)
    {
        Tree.Guard(depth);
        string word = Next("a formula");
        if (word == "true")
        {
            return Make(Kind.True, word, None);
        }

        if (word == "false")
        {
            return Make(Kind.False, word, None);
        }

        if (word != Open)
        {
            Refusal.Unless(IsName(word), $"'{word}' is not a formula");
            Use(word, "P0");
            return Make(Kind.Pred, word, None);
        }

        string head = Next("a connective, comparison or name after '('");
        Node result = head switch
        {
            "not" => Make(Kind.Not, head, [Formula(depth + 1)]),
            "and" => Make(Kind.And, head, [Formula(depth + 1), Formula(depth + 1)]),
            "or" => Make(Kind.Or, head, [Formula(depth + 1), Formula(depth + 1)]),
            "implies" => Make(Kind.Implies, head, [Formula(depth + 1), Formula(depth + 1)]),
            "forall" => Binder(Kind.Forall, depth),
            "exists" => Binder(Kind.Exists, depth),
            "=" => Make(Kind.Eq, head, [Term(depth + 1), Term(depth + 1)]),
            "<=" => Make(Kind.Le, head, [Term(depth + 1), Term(depth + 1)]),
            "<" => Make(Kind.Lt, head, [Term(depth + 1), Term(depth + 1)]),
            _ => Application(Kind.Pred, head, depth, "P"),
        };
        Expect(Close, "')'");
        return result;
    }

    public Node Term(int depth)
    {
        Tree.Guard(depth);
        string word = Next("a term");
        if (word != Open)
        {
            if (IsInteger(word))
            {
                return Intern(Kind.Int, string.Empty, None, BigInteger.Parse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
            }

            if (!IsName(word))
            {
                throw new Refusal($"'{word}' is not a term");
            }

            Use(word, "T0");
            return Make(Kind.Name, word, None);
        }

        string head = Next("an operator or function name after '('");
        Node result = head switch
        {
            "+" => Make(Kind.Add, head, [Term(depth + 1), Term(depth + 1)]),
            "-" => Make(Kind.Sub, head, [Term(depth + 1), Term(depth + 1)]),
            "*" => Make(Kind.Mul, head, [Term(depth + 1), Term(depth + 1)]),
            "/" => Make(Kind.Div, head, [Term(depth + 1), Term(depth + 1)]),
            "%" => Make(Kind.Rem, head, [Term(depth + 1), Term(depth + 1)]),
            "band" => Make(Kind.Band, head, [Term(depth + 1), Term(depth + 1)]),
            "bor" => Make(Kind.Bor, head, [Term(depth + 1), Term(depth + 1)]),
            "bxor" => Make(Kind.Bxor, head, [Term(depth + 1), Term(depth + 1)]),
            "shl" => Make(Kind.Shl, head, [Term(depth + 1), Term(depth + 1)]),
            "shr" => Make(Kind.Shr, head, [Term(depth + 1), Term(depth + 1)]),
            _ when Primitives.TryGetValue(head, out int arity) => Primitive(head, arity, depth),
            _ => Application(Kind.App, head, depth, "T"),
        };
        Expect(Close, "')'");
        return result;
    }

    private Node Primitive(string head, int arity, int depth)
    {
        var args = new Node[arity];
        for (int i = 0; i < arity; i++)
        {
            Refusal.Unless(!NextIs(Close), $"'{head}' takes exactly {arity} terms");
            args[i] = Term(depth + 1);
        }

        Refusal.Unless(NextIs(Close), $"'{head}' takes exactly {arity} terms");
        return Make(Kind.Primitive, head, args);
    }

    private Node Binder(Kind kind, int depth)
    {
        string name = Next("the name of the bound variable");
        Refusal.Unless(IsName(name), $"'{name}' cannot be a bound variable");
        Use(name, "T0");
        return Make(kind, name, [Formula(depth + 1)]);
    }

    private Node Application(Kind kind, string head, int depth, string role)
    {
        Refusal.Unless(IsName(head), $"'{head}' cannot follow '('");
        var args = new List<Node>();
        while (!NextIs(Close))
        {
            args.Add(Term(depth + 1));
        }

        Refusal.Unless(args.Count > 0, $"'({head})' has no arguments");
        Use(head, role + args.Count.ToString(CultureInfo.InvariantCulture));
        return Make(kind, head, args);
    }

    private void Use(string name, string role)
    {
        if (roles.TryGetValue(name, out string? earlier))
        {
            if (!string.Equals(earlier, role, StringComparison.Ordinal))
            {
                throw new Refusal($"the name '{name}' is used as {Describe(role)} here but as {Describe(earlier)} earlier");
            }
        }
        else
        {
            roles.Add(name, role);
        }
    }

    private static string Describe(string role) =>
        role switch
        {
            "T0" => "a variable or constant",
            "P0" => "a true-or-false name",
            _ => (role[0] == 'P' ? "a predicate with " : "a function with ") + role[1..] + " arguments",
        };

    public Node NameNode(string name) => Make(Kind.Name, name, None);

    public Node Build(Kind kind, string head, params Node[] args) => Make(kind, head, args);

    public Node Number(BigInteger value) => Intern(Kind.Int, string.Empty, None, value);

    private Node Make(Kind kind, string head, IReadOnlyList<Node> args) => Intern(kind, head, args, BigInteger.Zero);

    private Node Intern(Kind kind, string head, IReadOnlyList<Node> args, BigInteger value)
    {
        string key = string.Create(
            CultureInfo.InvariantCulture,
            $"{(int)kind}|{head}|{value}|{string.Join(',', args.Select(static a => a.Id))}");
        if (!interned.TryGetValue(key, out Node? node))
        {
            node = new Node(interned.Count + 1, kind, head, args, value);
            interned.Add(key, node);
        }

        return node;
    }

    public static bool IsName(string word) =>
        word.Length is >= 1 and <= ProofKernel.MaxNameLength
        && (char.IsAsciiLetter(word[0]) || word[0] == '_')
        && word.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_')
        && !Reserved.Contains(word)
        && !Primitives.ContainsKey(word);

    public static bool IsInteger(string word)
    {
        string digits = word.StartsWith('-') ? word[1..] : word;
        return digits.Length is >= 1 and <= ProofKernel.MaxDigits
            && digits.All(char.IsAsciiDigit)
            && (digits[0] != '0' || (digits.Length == 1 && digits.Length == word.Length));
    }
}
