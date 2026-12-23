using System.Globalization;
using System.Numerics;

namespace Agni.Kernel;

internal sealed class Checker
{
    private readonly int budget;

    private readonly Reader reader = new(new Dictionary<string, string>(StringComparer.Ordinal));

    private readonly List<Node> facts = [];

    private readonly List<int> scopeOf = [];

    private readonly List<int> open = [];

    private readonly HashSet<int> openSet = [];

    private readonly List<Node> assumptions = [];

    private readonly Dictionary<int, (Form Form, bool Equality)> literals = [];

    private readonly HashSet<int> products = [];

    private int step;

    private long linWork;

    private long polyWork;

    private readonly Polynomials polyForms = new();

    public Checker(int budget)
    {
        this.budget = budget;
    }

    public KernelResult Run(string goalText, IReadOnlyList<string> assumptionTexts, string certificate)
    {
        try
        {
            Refusal.Unless(certificate.Length <= ProofKernel.MaxCertificateChars, $"a certificate may hold at most {ProofKernel.MaxCertificateChars} characters");
            Node goal = ReadGiven(goalText, "the goal");
            for (int i = 0; i < assumptionTexts.Count; i++)
            {
                assumptions.Add(ReadGiven(assumptionTexts[i], $"assumption {i + 1}"));
            }

            List<string> lines = Lines(certificate);
            Refusal.Unless(
                string.Equals(lines[0], ProofKernel.Header, StringComparison.Ordinal),
                $"the first line must be exactly '{ProofKernel.Header}'");
            Refusal.Unless(lines.Count > 1, "the certificate has no steps");
            for (step = 1; step < lines.Count; step++)
            {
                if (step > budget)
                {
                    throw new Refusal($"the step budget of {budget} steps is used up");
                }

                Refusal.Unless(lines[step].AsSpan().Trim(' ').Length > 0, "empty lines are not allowed");
                reader.Load(lines[step]);
                if (!string.Equals(reader.Next("the step number"), step.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    throw new Refusal($"this line must start with its step number {step}; steps are numbered 1, 2, 3 and so on");
                }

                Node fact = Apply(reader.Next("a rule name"), goal);
                facts.Add(fact);
                scopeOf.Add(open.Count > 0 ? open[^1] : 0);
            }

            step = lines.Count - 1;
            Refusal.Unless(open.Count == 0, $"the certificate ends inside the scope opened by assume step {(open.Count > 0 ? open[^1] : 0)}");
            Refusal.Unless(facts[^1].Kind == Kind.False, "the last step must conclude false");
            return new KernelResult(KernelVerdict.Accepted, step, "accepted");
        }
        catch (Refusal refusal)
        {
            return new KernelResult(KernelVerdict.Refused, step, refusal.Message);
        }
    }

    private Node ReadGiven(string text, string what)
    {
        try
        {
            reader.Load(text);
            return reader.Whole(what);
        }
        catch (Refusal refusal)
        {
            throw new Refusal($"{what} cannot be read: {refusal.Message}", refusal);
        }
    }

    private static List<string> Lines(string certificate)
    {
        var lines = new List<string>();
        int start = 0;
        while (start <= certificate.Length)
        {
            int end = certificate.IndexOf('\n', start);
            if (end < 0)
            {
                lines.Add(certificate[start..]);
                break;
            }

            lines.Add(certificate[start..end]);
            start = end + 1;
        }

        if (lines.Count > 1 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private Node Fact()
    {
        int cited = reader.Ref(step);
        int scope = scopeOf[cited - 1];
        Refusal.Unless(scope == 0 || openSet.Contains(scope), $"step {cited} is inside an assume scope that is already closed");
        return facts[cited - 1];
    }

    private static void Need(bool condition, string rule) =>
        Refusal.Unless(condition, $"the result does not follow by {rule}");

    private static void Shape(bool condition, string rule, string wanted) =>
        Refusal.Unless(condition, $"{rule} needs {wanted}");

    private Node DivisionFact(Node a, BigInteger k)
    {
        Node divisor = reader.Number(k);
        Node zero = reader.Number(BigInteger.Zero);
        Node q = reader.Build(Kind.Div, "/", a, divisor);
        Node r = reader.Build(Kind.Rem, "%", a, divisor);
        Node sum = reader.Build(Kind.Add, "+", reader.Build(Kind.Mul, "*", divisor, q), r);
        Node below = reader.Build(Kind.Lt, "<", r, reader.Number(BigInteger.Abs(k)));
        Node above = reader.Build(Kind.Lt, "<", reader.Number(-BigInteger.Abs(k)), r);
        Node positive = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Le, "<=", zero, a), reader.Build(Kind.Le, "<=", zero, r));
        Node negative = reader.Build(Kind.Implies, "implies", reader.Build(Kind.Le, "<=", a, zero), reader.Build(Kind.Le, "<=", r, zero));
        Node signs = reader.Build(Kind.And, "and", positive, negative);
        Node bounds = reader.Build(Kind.And, "and", above, signs);
        return reader.Build(Kind.And, "and", reader.Build(Kind.Eq, "=", a, sum), reader.Build(Kind.And, "and", below, bounds));
    }

    private static bool Bound(Node low, Node high) =>
        Tree.Is(low, Kind.Le) && Tree.Is(low.A, Kind.Int) && Tree.Is(high, Kind.Le) && Tree.Is(high.B, Kind.Int) && Tree.Same(low.B, high.A);

    private Node Apply(string rule, Node goal)
    {
        switch (rule)
        {
            case "hyp":
            {
                BigInteger index = reader.Integer("an assumption number");
                Node c = reader.Conclusion();
                if (index < 1 || index > assumptions.Count)
                {
                    throw new Refusal($"there is no assumption {index}; the caller gave {assumptions.Count}");
                }

                Need(Tree.Same(c, assumptions[(int)index - 1]), rule);
                return c;
            }

            case "goal":
            {
                Node c = reader.Conclusion();
                Need(Tree.Is(c, Kind.Not) && Tree.Same(c.A, goal), rule + " (the result must be (not G) for the caller's goal G)");
                return c;
            }

            case "assume":
            {
                Node c = reader.Conclusion();
                open.Add(step);
                openSet.Add(step);
                return c;
            }

            case "close":
            {
                int opened = reader.Ref(step);
                Node contradiction = Fact();
                Node c = reader.Conclusion();
                Refusal.Unless(open.Count > 0 && opened == open[^1], "close must name the innermost open assume step");
                Shape(contradiction.Kind == Kind.False, rule, "a cited step that concludes false");
                Need(Tree.Is(c, Kind.Not) && Tree.Same(c.A, facts[opened - 1]), rule);
                openSet.Remove(opened);
                open.RemoveAt(open.Count - 1);
                return c;
            }

            case "true":
            {
                Node c = reader.Conclusion();
                Need(c.Kind == Kind.True, rule);
                return c;
            }

            case "contra":
            {
                Node a = Fact();
                Node b = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(b, Kind.Not) && Tree.Same(b.A, a), rule, "a step A and a step (not A)");
                Need(c.Kind == Kind.False, rule);
                return c;
            }

            case "notnot":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Not, Kind.Not), rule, "a step (not (not A))");
                Need(Tree.Same(c, a.A.A), rule);
                return c;
            }

            case "and-intro":
            {
                Node a = Fact();
                Node b = Fact();
                Node c = reader.Conclusion();
                Need(Tree.Is(c, Kind.And) && Tree.Same(c.A, a) && Tree.Same(c.B, b), rule);
                return c;
            }

            case "and-elim":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.And), rule, "a step (and A B)");
                Need(Tree.Same(c, a.A) || Tree.Same(c, a.B), rule);
                return c;
            }

            case "or-intro":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Need(Tree.Is(c, Kind.Or) && (Tree.Same(c.A, a) || Tree.Same(c.B, a)), rule);
                return c;
            }

            case "or-elim":
            {
                Node a = Fact();
                Node b = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Or) && Tree.Is(b, Kind.Not), rule, "a step (or A B) and a step (not A) or (not B)");
                Need((Tree.Same(b.A, a.A) && Tree.Same(c, a.B)) || (Tree.Same(b.A, a.B) && Tree.Same(c, a.A)), rule);
                return c;
            }

            case "imp-elim":
            {
                Node a = Fact();
                Node b = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Implies) && Tree.Same(b, a.A), rule, "a step (implies A B) and a step A");
                Need(Tree.Same(c, a.B), rule);
                return c;
            }

            case "imp-or":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Implies), rule, "a step (implies A B)");
                Need(Tree.Is(c, Kind.Or) && Tree.Is(c.A, Kind.Not) && Tree.Same(c.A.A, a.A) && Tree.Same(c.B, a.B), rule);
                return c;
            }

            case "not-and":
            case "not-or":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Kind inner = rule == "not-and" ? Kind.And : Kind.Or;
                Kind outer = rule == "not-and" ? Kind.Or : Kind.And;
                Shape(Tree.Is(a, Kind.Not, inner), rule, rule == "not-and" ? "a step (not (and A B))" : "a step (not (or A B))");
                Need(
                    Tree.Is(c, outer) && Tree.Is(c.A, Kind.Not) && Tree.Is(c.B, Kind.Not)
                    && Tree.Same(c.A.A, a.A.A) && Tree.Same(c.B.A, a.A.B),
                    rule);
                return c;
            }

            case "not-imp":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Not, Kind.Implies), rule, "a step (not (implies A B))");
                Need(Tree.Is(c, Kind.And) && Tree.Same(c.A, a.A.A) && Tree.Is(c.B, Kind.Not) && Tree.Same(c.B.A, a.A.B), rule);
                return c;
            }

            case "not-forall":
            case "not-exists":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Kind inner = rule == "not-forall" ? Kind.Forall : Kind.Exists;
                Kind outer = rule == "not-forall" ? Kind.Exists : Kind.Forall;
                Shape(Tree.Is(a, Kind.Not, inner), rule, rule == "not-forall" ? "a step (not (forall x A))" : "a step (not (exists x A))");
                Need(
                    Tree.Is(c, outer) && string.Equals(c.Head, a.A.Head, StringComparison.Ordinal)
                    && Tree.Is(c.A, Kind.Not) && Tree.Same(c.A.A, a.A.A),
                    rule);
                return c;
            }

            case "inst":
            {
                Node a = Fact();
                Node term = reader.Term(0);
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Forall), rule, "a step (forall x A)");
                Need(Matching.Instance(a.A, c, a.Head, term), rule);
                return c;
            }

            case "witness":
            {
                Node a = Fact();
                Shape(Tree.Is(a, Kind.Exists), rule, "a step (exists x A)");
                string name = reader.FreshName();
                Node c = reader.Conclusion();
                Need(Matching.Instance(a.A, c, a.Head, reader.NameNode(name)), rule);
                return c;
            }

            case "alpha":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Need(Matching.Alpha(a, c), rule);
                return c;
            }

            case "refl":
            {
                Node c = reader.Conclusion();
                Need(Tree.Is(c, Kind.Eq) && Tree.Same(c.A, c.B), rule);
                return c;
            }

            case "subst":
            {
                Node equality = Fact();
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(equality, Kind.Eq), rule, "a first step (= s t)");
                Need(Matching.Replaced(a, c, equality.A, equality.B), rule);
                return c;
            }

            case "neq":
            {
                Node a = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(a, Kind.Not, Kind.Eq), rule, "a step (not (= s t))");
                Node s = a.A.A;
                Node t = a.A.B;
                Need(
                    Tree.Is(c, Kind.Or) && Tree.Is(c.A, Kind.Lt) && Tree.Is(c.B, Kind.Lt)
                    && Tree.Same(c.A.A, s) && Tree.Same(c.A.B, t) && Tree.Same(c.B.A, t) && Tree.Same(c.B.B, s),
                    rule);
                return c;
            }

            case "lin":
            {
                var premises = new List<(Node Fact, BigInteger Factor)>();
                while (!reader.NextIs(":"))
                {
                    Node a = Fact();
                    premises.Add((a, reader.Integer("a whole-number factor")));
                }

                Node c = reader.Conclusion();
                linWork = Linear.Sum(premises, c, literals, products, linWork);
                return c;
            }

            case "div":
            {
                Node a = reader.Term(0);
                BigInteger k = reader.Integer("a whole-number divisor");
                Node c = reader.Conclusion();
                Refusal.Unless(!k.IsZero, "div needs a divisor other than 0");
                Need(Tree.Same(c, DivisionFact(a, k)), rule);
                return c;
            }

            case "mulbound":
            {
                Node lowA = Fact();
                Node highA = Fact();
                Node lowB = Fact();
                Node highB = Fact();
                Node c = reader.Conclusion();
                Shape(
                    Bound(lowA, highA) && Bound(lowB, highB),
                    rule,
                    "steps (<= l a), (<= a h), (<= m b) and (<= b k), in this order, where l, h, m and k are whole numbers");
                linWork += ProofKernel.MulboundWork;
                Refusal.Unless(linWork <= ProofKernel.LinWorkLimit, $"the lin work limit of {ProofKernel.LinWorkLimit} is used up");
                BigInteger[] corners = [lowA.A.Value * lowB.A.Value, lowA.A.Value * highB.B.Value, highA.B.Value * lowB.A.Value, highA.B.Value * highB.B.Value];
                Node product = reader.Build(Kind.Mul, "*", lowA.B, lowB.B);
                Node least = reader.Build(Kind.Le, "<=", reader.Number(corners.Min()), product);
                Node most = reader.Build(Kind.Le, "<=", product, reader.Number(corners.Max()));
                Need(Tree.Same(c, reader.Build(Kind.And, "and", least, most)), rule);
                if (products.Add(product.Id))
                {
                    literals.Clear();
                }

                return c;
            }

            case "divbound":
            {
                Node divisor = Fact();
                Node dividend = Fact();
                Node c = reader.Conclusion();
                Shape(Tree.Is(divisor, Kind.Le) && Tree.Is(divisor.A, Kind.Int) && divisor.A.Value.IsOne, rule, "a first step (<= 1 d)");
                bool nonNegative = Tree.Is(dividend, Kind.Le) && Tree.Is(dividend.A, Kind.Int) && dividend.A.Value.IsZero;
                Shape(
                    nonNegative || (Tree.Is(dividend, Kind.Le) && Tree.Is(dividend.B, Kind.Int) && dividend.B.Value.IsZero),
                    rule,
                    "a second step (<= 0 a) or (<= a 0)");
                Node zero = reader.Number(BigInteger.Zero);
                Node a = nonNegative ? dividend.B : dividend.A;
                Node q = reader.Build(Kind.Div, "/", a, divisor.B);
                Node low = reader.Build(Kind.Le, "<=", nonNegative ? zero : a, q);
                Node high = reader.Build(Kind.Le, "<=", q, nonNegative ? a : zero);
                Need(Tree.Same(c, reader.Build(Kind.And, "and", low, high)), rule);
                return c;
            }

            case "bits" or "mask" or "field" or "shift" or "eval" or "cases":
                return BitRules.Apply(rule, reader, Fact, ref polyWork);
            case "plin" or "mul" or "sq" or "divt":
                return NonLinearRules.Apply(rule, reader, Fact, polyForms, ref polyWork);
            case "fkind" or "fspecial" or "fround" or "fnear" or "fmono" or "fconv":
                return FloatRules.Apply(rule, reader);
            case "tbasic" or "tjoin" or "tpart" or "tchar" or "text" or "tord" or "ttrans":
                return TextRules.Apply(rule, reader);

            default:
                throw new Refusal($"'{rule}' is not a rule of the kernel");
        }
    }
}
