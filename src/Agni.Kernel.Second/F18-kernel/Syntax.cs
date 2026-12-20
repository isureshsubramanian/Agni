using System.Globalization;
using System.Numerics;

namespace Agni.Kernel.Second;

internal sealed class InvalidProofException(string message) : Exception(message);

internal sealed class Node(string kind, string name, BigInteger value, bool term, params Node[] children)
{
    internal string Kind { get; } = kind;
    internal string Name { get; } = name;
    internal BigInteger Value { get; } = value;
    internal bool Term { get; } = term;
    internal Node[] Children { get; } = children;
    internal static Node Make(string kind, params Node[] children) => new(kind, "", BigInteger.Zero, false, children);
    internal static Node Operation(string kind, params Node[] children) => new(kind, "", BigInteger.Zero, true, children);
    internal static Node Integer(BigInteger value) => new("integer", "", value, true);
    internal static Node Variable(string name) => new("name", name, BigInteger.Zero, true);

    internal static bool SameHead(Node a, Node b) => a.Kind == b.Kind && a.Name == b.Name &&
        a.Value == b.Value && a.Term == b.Term && a.Children.Length == b.Children.Length;

    internal static bool Identical(Node a, Node b)
    {
        Stack<(Node Left, Node Right)> pending = new();
        pending.Push((a, b));
        while (pending.TryPop(out var pair))
        {
            if (!SameHead(pair.Left, pair.Right))
            {
                return false;
            }
            for (int i = 0; i < pair.Left.Children.Length; i++)
            {
                pending.Push((pair.Left.Children[i], pair.Right.Children[i]));
            }
        }
        return true;
    }

    internal HashSet<string> Names()
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        Stack<Node> pending = new();
        pending.Push(this);
        while (pending.TryPop(out Node? node))
        {
            if (node.Name.Length != 0)
            {
                names.Add(node.Name);
            }
            foreach (Node child in node.Children)
            {
                pending.Push(child);
            }
        }
        return names;
    }
}

internal sealed class Reader
{
    internal const int MaxDepth = 1000;
    private readonly List<string> words = [];
    private readonly Dictionary<string, string> roles;
    private int position;

    internal Reader(string text, Dictionary<string, string> roles)
    {
        this.roles = roles;
        Require(text.Length <= 1_000_000, "Text exceeds line limit.");
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i == text.Length ? ' ' : text[i];
            Require(c is >= ' ' and <= '~', "Invalid character.");
            if (c is ' ' or '(' or ')' or ':')
            {
                if (start >= 0)
                {
                    words.Add(text[start..i]);
                    start = -1;
                }
                if (c != ' ')
                {
                    words.Add(c.ToString());
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }
    }

    internal bool End => position == words.Count;
    internal string Peek => End ? "" : words[position];
    internal string Take()
    {
        Require(!End, "Missing word.");
        return words[position++];
    }
    internal void Expect(string word) => Require(Take() == word, "Unexpected word.");
    internal static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidProofException(reason);
        }
    }
    internal static bool IsName(string word)
    {
        if (word.Length is < 1 or > 200 || !(char.IsAsciiLetter(word[0]) || word[0] == '_'))
        {
            return false;
        }
        foreach (char c in word)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }
        return Version5Arity(word) == 0 && word is not ("true" or "false" or "not" or "and" or "or" or "implies" or
            "forall" or "exists" or "hyp" or "goal" or "assume" or "close" or "contra" or
            "notnot" or "inst" or "witness" or "alpha" or "refl" or "subst" or "neq" or "lin" or "agni" or "div" or
            "mulbound" or "divbound" or "plin" or "mul" or "sq" or "divt" or "bits" or "mask" or "field" or
            "shift" or "eval" or "cases" or "band" or "bor" or "bxor" or "shl" or "shr" or
            "fkind" or "fspecial" or "fround" or "fnear" or "fmono" or "fconv" or
            "tbasic" or "tjoin" or "tpart" or "tchar" or "text" or "tord" or "ttrans");
    }
    internal static int Version5Arity(string head) => head switch
    {
        "ffrom" or "fto" or "fval" or "tlen" or "tone" => 1,
        "fadd" or "fsub" or "fmul" or "fdiv" or "frem" or "tat" or "tcat" or "tcmp" => 2,
        "tsub" => 3,
        _ => 0,
    };

    internal static BigInteger Integer(string word)
    {
        int offset = word.StartsWith('-') ? 1 : 0;
        int digits = word.Length - offset;
        Require(digits is >= 1 and <= 1000, "Invalid integer length.");
        Require(word[offset] != '0' || word == "0", "Noncanonical integer.");
        for (int i = offset; i < word.Length; i++)
        {
            Require(char.IsAsciiDigit(word[i]), "Invalid integer.");
        }
        return BigInteger.Parse(word, CultureInfo.InvariantCulture);
    }
    internal void Register(string name, string role)
    {
        Require(IsName(name), "Invalid name.");
        Require(!roles.TryGetValue(name, out string? old) || old == role, "Name role conflict.");
        roles[name] = role;
    }
    internal string Fresh()
    {
        string name = Take();
        Require(!roles.ContainsKey(name), "Name is not fresh.");
        Register(name, "variable");
        return name;
    }

    private sealed class Frame(string kind, string name, bool term, bool childTerm, int count)
    {
        internal string Kind { get; } = kind;
        internal string Name { get; } = name;
        internal bool Term { get; } = term;
        internal bool ChildTerm { get; } = childTerm;
        internal int Count { get; } = count;
        internal List<Node> Children { get; } = [];
    }

    internal Node ReadNode(bool term = false)
    {
        Stack<Frame> frames = new();
        bool expectedTerm = term;
        while (true)
        {
            Require(frames.Count <= MaxDepth, "Nesting exceeds limit.");
            string word = Take();
            Node node;
            if (word == "(")
            {
                string head = Take();
                string name = "";
                int count;
                bool childTerm;
                string kind = head;
                if (expectedTerm && head is "+" or "-" or "*" or "/" or "%" or "band" or "bor" or "bxor" or "shl" or "shr")
                {
                    count = 2;
                    childTerm = true;
                }
                else if (expectedTerm && Version5Arity(head) is > 0 and var arity)
                {
                    count = arity;
                    childTerm = true;
                }
                else if (!expectedTerm && head is "not" or "and" or "or" or "implies" or "forall" or "exists")
                {
                    count = head is "not" or "forall" or "exists" ? 1 : 2;
                    childTerm = false;
                    if (head is "forall" or "exists")
                    {
                        name = Take();
                        Register(name, "variable");
                    }
                }
                else if (!expectedTerm && head is "=" or "<=" or "<")
                {
                    count = 2;
                    childTerm = true;
                }
                else
                {
                    Require(IsName(head), "Invalid application head.");
                    kind = "application";
                    name = head;
                    count = -1;
                    childTerm = true;
                }
                frames.Push(new Frame(kind, name, expectedTerm, childTerm, count));
                expectedTerm = childTerm;
                continue;
            }
            if (expectedTerm)
            {
                if (IsName(word))
                {
                    Register(word, "variable");
                    node = Node.Variable(word);
                }
                else
                {
                    node = new Node("integer", "", Integer(word), true);
                }
            }
            else if (word is "true" or "false")
            {
                node = Node.Make(word);
            }
            else
            {
                Register(word, "boolean");
                node = new Node("name", word, BigInteger.Zero, false);
            }
            while (true)
            {
                if (frames.Count == 0)
                {
                    return node;
                }
                Frame frame = frames.Peek();
                frame.Children.Add(node);
                if (frame.Count < 0 ? Peek != ")" : frame.Children.Count < frame.Count)
                {
                    expectedTerm = frame.ChildTerm;
                    break;
                }
                Expect(")");
                frames.Pop();
                if (frame.Kind == "application")
                {
                    Register(frame.Name, (frame.Term ? "function" : "predicate") + frame.Children.Count.ToString(CultureInfo.InvariantCulture));
                }
                node = new Node(frame.Kind, frame.Name, BigInteger.Zero, frame.Term, [.. frame.Children]);
            }
        }
    }
}

internal sealed class AtomComparer : IEqualityComparer<Node>
{
    public bool Equals(Node? x, Node? y) => x is null ? y is null : y is not null && Node.Identical(x, y);
    public int GetHashCode(Node obj)
    {
        HashCode hash = new();
        Stack<Node> pending = new();
        pending.Push(obj);
        while (pending.TryPop(out Node? node))
        {
            hash.Add(node.Kind, StringComparer.Ordinal);
            hash.Add(node.Name, StringComparer.Ordinal);
            hash.Add(node.Value);
            hash.Add(node.Children.Length);
            foreach (Node child in node.Children)
            {
                pending.Push(child);
            }
        }
        return hash.ToHashCode();
    }
}
