using System.Globalization;
using System.Numerics;

namespace Agni.Kernel.Second;

public sealed record SecondResult(bool Accepted, int Step, string Reason);

public static class SecondChecker
{
    public const int DefaultStepBudget = 100_000;

    public static SecondResult Check(string goal, IReadOnlyList<string> assumptions, string certificate, int stepBudget)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(assumptions);
        ArgumentNullException.ThrowIfNull(certificate);
        foreach (string assumption in assumptions)
        {
            ArgumentNullException.ThrowIfNull(assumption);
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(stepBudget, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stepBudget, 10_000_000);
        return new CheckState().Run(goal, assumptions, certificate, stepBudget);
    }

    private sealed class CheckState
    {
        private readonly Dictionary<string, string> roles = new(StringComparer.Ordinal);
        private readonly List<(Node Formula, int Scope)> steps = [];
        private readonly List<int> scopes = [];
        private readonly HashSet<int> openScopes = [];
        private readonly List<Node> hypotheses = [];
        private readonly HashSet<Node> boundedProducts = new(new AtomComparer());
        private readonly PolynomialWork polynomialWork = new();
        private BigInteger linearWork;
        private Node goal = Node.Make("false");

        internal SecondResult Run(string goalText, IReadOnlyList<string> assumptionTexts, string certificate, int budget)
        {
            int step = 0;
            try
            {
                Reader.Require(certificate.Length <= 8_000_000, "Certificate exceeds size limit.");
                goal = Formula(goalText);
                foreach (string text in assumptionTexts)
                {
                    hypotheses.Add(Formula(text));
                }
                string[] lines = certificate.Split('\n');
                int length = lines.Length;
                if (lines[^1].Length == 0)
                {
                    length--;
                }
                Reader.Require(length > 0 && lines[0] == "agni-certificate 1", "Invalid header.");
                Reader.Require(length > 1, "Certificate has no steps.");
                for (step = 1; step < length; step++)
                {
                    Reader.Require(step <= budget, "Step budget exceeded.");
                    ReadStep(lines[step], step);
                }
                step = length - 1;
                Reader.Require(scopes.Count == 0, "Unclosed assumption scope.");
                Reader.Require(steps[^1].Formula.Kind == "false", "Last result is not false.");
                return new SecondResult(true, step, "All steps and ending checked.");
            }
            catch (InvalidProofException exception)
            {
                return new SecondResult(false, step, exception.Message);
            }
        }

        private Node Formula(string text)
        {
            Reader reader = new(text, roles);
            Node formula = reader.ReadNode();
            Reader.Require(reader.End, "Trailing words after formula.");
            return formula;
        }

        private int Reference(Reader reader, int current, bool visibility = true)
        {
            string word = reader.Take();
            Reader.Require(word.Length is >= 2 and <= 10 && word[0] == '#' && word[1] is >= '1' and <= '9', "Invalid step reference.");
            for (int i = 1; i < word.Length; i++)
            {
                Reader.Require(char.IsAsciiDigit(word[i]), "Invalid step reference.");
            }
            BigInteger number = Reader.Integer(word[1..]);
            Reader.Require(number < current, "Reference must cite an earlier step.");
            int index = (int)number;
            int scope = steps[index - 1].Scope;
            Reader.Require(!visibility || scope == 0 || openScopes.Contains(scope), "Reference is out of scope.");
            return index;
        }

        private void ReadStep(string text, int step)
        {
            Reader reader = new(text, roles);
            reader.Expect(step.ToString(CultureInfo.InvariantCulture));
            string rule = reader.Take();
            List<int> references = [];
            List<(Node Premise, BigInteger Factor)> linearPremises = [];
            List<(Node Premise, Node Factor)> polynomialPremises = [];
            int width = 0;
            int start = 0;
            BigInteger index = BigInteger.Zero;
            Node? term = null;
            Node? otherTerm = null;
            Node? thirdTerm = null;
            string binder = "";
            int direction = 0;
            switch (rule)
            {
                case "fkind":
                case "fspecial":
                case "fround":
                case "fnear":
                case "fmono":
                case "fconv":
                case "tbasic":
                case "tjoin":
                case "tpart":
                case "tchar":
                case "text":
                case "tord":
                case "ttrans":
                    term = reader.ReadNode(true);
                    if (rule is "fnear" or "fmono" or "tjoin" or "tpart" or "text" or "tord" or "ttrans")
                    {
                        otherTerm = reader.ReadNode(true);
                    }
                    if (rule is "tpart" or "ttrans")
                    {
                        thirdTerm = reader.ReadNode(true);
                    }
                    if (rule is "tbasic" or "tjoin" or "tpart" or "text")
                    {
                        binder = reader.Fresh();
                    }
                    if (rule == "fnear")
                    {
                        width = Factor(reader, -1100, 1100);
                        direction = Factor(reader, -1, 1);
                        Reader.Require(direction != 0, "Invalid rounding direction.");
                    }
                    break;
                case "div":
                    term = reader.ReadNode(true);
                    index = Reader.Integer(reader.Take());
                    break;
                case "bits":
                    term = reader.ReadNode(true);
                    otherTerm = reader.ReadNode(true);
                    width = Factor(reader, 1, 64);
                    break;
                case "mask":
                case "shift":
                    term = reader.ReadNode(true);
                    width = Factor(reader, rule == "mask" ? 1 : 0, 63);
                    break;
                case "field":
                    term = reader.ReadNode(true);
                    start = Factor(reader, 1, 62);
                    width = Factor(reader, start + 1, 63);
                    break;
                case "sq":
                case "eval":
                    term = reader.ReadNode(true);
                    break;
                case "divt":
                    references.Add(Reference(reader, step));
                    term = reader.ReadNode(true);
                    break;
                case "mulbound":
                    for (int i = 0; i < 4; i++)
                    {
                        references.Add(Reference(reader, step));
                    }
                    break;
                case "cases":
                    while (references.Count < 6 && reader.Peek != ":")
                    {
                        references.Add(Reference(reader, step));
                    }
                    Reader.Require(references.Count is 2 or 4 or 6, "Invalid number of cases references.");
                    break;
                case "plin":
                    do
                    {
                        int reference = Reference(reader, step);
                        polynomialPremises.Add((steps[reference - 1].Formula, reader.ReadNode(true)));
                    }
                    while (reader.Peek != ":");
                    break;
                case "hyp":
                    index = Reader.Integer(reader.Take());
                    break;
                case "goal":
                case "assume":
                case "true":
                case "refl":
                    break;
                case "close":
                    references.Add(Reference(reader, step, false));
                    references.Add(Reference(reader, step));
                    break;
                case "mul":
                case "divbound":
                case "contra":
                case "and-intro":
                case "or-elim":
                case "imp-elim":
                case "subst":
                    references.Add(Reference(reader, step));
                    references.Add(Reference(reader, step));
                    break;
                case "notnot":
                case "and-elim":
                case "or-intro":
                case "imp-or":
                case "not-and":
                case "not-or":
                case "not-imp":
                case "not-forall":
                case "not-exists":
                case "alpha":
                case "neq":
                    references.Add(Reference(reader, step));
                    break;
                case "inst":
                    references.Add(Reference(reader, step));
                    term = reader.ReadNode(true);
                    break;
                case "witness":
                    references.Add(Reference(reader, step));
                    term = Node.Variable(reader.Fresh());
                    break;
                case "lin":
                    do
                    {
                        int reference = Reference(reader, step);
                        BigInteger factor = Reader.Integer(reader.Take());
                        linearPremises.Add((steps[reference - 1].Formula, factor));
                    }
                    while (reader.Peek != ":");
                    break;
                default:
                    throw new InvalidProofException("Unknown rule.");
            }
            reader.Expect(":");
            Node result = reader.ReadNode();
            Reader.Require(reader.End, "Trailing words after step.");
            Node a = references.Count > 0 ? steps[references[0] - 1].Formula : Node.Make("false");
            Node b = references.Count > 1 ? steps[references[1] - 1].Formula : Node.Make("false");
            bool valid;
            switch (rule)
            {
                case "fkind":
                case "fspecial":
                case "fround":
                case "fnear":
                case "fmono":
                case "fconv":
                    valid = Node.Identical(result, DecimalFacts.Build(rule, term!, otherTerm, width, direction));
                    break;
                case "tbasic":
                case "tjoin":
                case "tpart":
                case "tchar":
                case "text":
                case "tord":
                case "ttrans":
                    valid = Node.Identical(result, TextFacts.Build(rule, term!, otherTerm, thirdTerm, binder));
                    break;
                case "div":
                    valid = term is not null && !index.IsZero && Node.Identical(result, DivisionFact(term, index));
                    break;
                case "hyp":
                    valid = index >= 1 && index <= hypotheses.Count && Node.Identical(result, hypotheses[(int)index - 1]);
                    break;
                case "goal":
                    valid = Node.Identical(result, Node.Make("not", goal));
                    break;
                case "assume":
                    scopes.Add(step);
                    openScopes.Add(step);
                    valid = true;
                    break;
                case "close":
                    valid = scopes.Count > 0 && scopes[^1] == references[0] && b.Kind == "false" &&
                        Node.Identical(result, Node.Make("not", a));
                    if (valid)
                    {
                        openScopes.Remove(scopes[^1]);
                        scopes.RemoveAt(scopes.Count - 1);
                    }
                    break;
                case "true":
                    valid = result.Kind == "true";
                    break;
                case "contra":
                    valid = Node.Identical(b, Node.Make("not", a)) && result.Kind == "false";
                    break;
                case "notnot":
                    valid = a.Kind == "not" && a.Children[0].Kind == "not" && Node.Identical(result, a.Children[0].Children[0]);
                    break;
                case "and-intro":
                    valid = Node.Identical(result, Node.Make("and", a, b));
                    break;
                case "and-elim":
                    valid = a.Kind == "and" && (Node.Identical(result, a.Children[0]) || Node.Identical(result, a.Children[1]));
                    break;
                case "or-intro":
                    valid = result.Kind == "or" && (Node.Identical(a, result.Children[0]) || Node.Identical(a, result.Children[1]));
                    break;
                case "or-elim":
                    valid = a.Kind == "or" && b.Kind == "not" &&
                        ((Node.Identical(b.Children[0], a.Children[0]) && Node.Identical(result, a.Children[1])) ||
                        (Node.Identical(b.Children[0], a.Children[1]) && Node.Identical(result, a.Children[0])));
                    break;
                case "imp-elim":
                    valid = a.Kind == "implies" && Node.Identical(b, a.Children[0]) && Node.Identical(result, a.Children[1]);
                    break;
                case "imp-or":
                    valid = a.Kind == "implies" && Node.Identical(result, Node.Make("or", Node.Make("not", a.Children[0]), a.Children[1]));
                    break;
                case "not-and":
                case "not-or":
                case "not-imp":
                case "not-forall":
                case "not-exists":
                    valid = NegationRule(rule, a, result);
                    break;
                case "inst":
                case "witness":
                    valid = a.Kind == (rule == "inst" ? "forall" : "exists") && term is not null &&
                        Matching.Instance(a.Children[0], result, a.Name, term);
                    break;
                case "alpha":
                    valid = Matching.Alpha(a, result);
                    break;
                case "refl":
                    valid = result.Kind == "=" && Node.Identical(result.Children[0], result.Children[1]);
                    break;
                case "subst":
                    valid = a.Kind == "=" && Matching.Replacement(b, result, a.Children[0], a.Children[1]);
                    break;
                case "neq":
                    valid = a.Kind == "not" && a.Children[0].Kind == "=" &&
                        Node.Identical(result, Node.Make("or",
                            Node.Make("<", a.Children[0].Children[0], a.Children[0].Children[1]),
                            Node.Make("<", a.Children[0].Children[1], a.Children[0].Children[0])));
                    break;
                case "lin":
                    valid = Linear.Verify(linearPremises, result, boundedProducts, ref linearWork);
                    break;
                case "mulbound":
                    linearWork += 4;
                    Reader.Require(linearWork <= 200_000, "Linear work limit exceeded.");
                    valid = Node.Identical(result, ArithmeticFacts.ProductBounds(a, b,
                        steps[references[2] - 1].Formula, steps[references[3] - 1].Formula, out Node product));
                    if (valid)
                    {
                        boundedProducts.Add(product);
                    }
                    break;
                case "divbound":
                    valid = ArithmeticFacts.QuotientBounds(a, b, result);
                    break;
                case "plin":
                    valid = new Polynomial(polynomialWork).Verify(polynomialPremises, result);
                    break;
                case "mul":
                    valid = Node.Identical(result, ArithmeticFacts.ProductSign(a, b));
                    break;
                case "sq":
                    valid = Node.Identical(result, ArithmeticFacts.Square(term!));
                    break;
                case "divt":
                    valid = Node.Identical(result, ArithmeticFacts.TermDivision(a, term!));
                    break;
                case "bits":
                    valid = Node.Identical(result, ArithmeticFacts.Bits(term!, otherTerm!, width));
                    break;
                case "mask":
                    valid = Node.Identical(result, ArithmeticFacts.Mask(term!, width));
                    break;
                case "field":
                    valid = Node.Identical(result, ArithmeticFacts.Field(term!, start, width));
                    break;
                case "shift":
                    valid = Node.Identical(result, ArithmeticFacts.Shift(term!, width));
                    break;
                case "eval":
                    valid = Evaluation.ClosedTerm(term!, result, polynomialWork);
                    break;
                case "cases":
                    valid = Evaluation.Cases(references.ConvertAll(reference => steps[reference - 1].Formula), result, polynomialWork);
                    break;
                default:
                    throw new InvalidProofException("Unknown rule.");
            }
            Reader.Require(valid, "Rule condition does not hold.");
            steps.Add((result, scopes.Count == 0 ? 0 : scopes[^1]));
        }

        private static int Factor(Reader reader, int minimum, int maximum)
        {
            BigInteger value = Reader.Integer(reader.Take());
            Reader.Require(value >= minimum && value <= maximum, "Factor is out of range.");
            return (int)value;
        }

        private static Node DivisionFact(Node term, BigInteger divisor)
        {
            Node k = new("integer", "", divisor, true);
            Node magnitude = new("integer", "", BigInteger.Abs(divisor), true);
            Node negativeMagnitude = new("integer", "", -BigInteger.Abs(divisor), true);
            Node zero = new("integer", "", BigInteger.Zero, true);
            Node quotient = new("/", "", BigInteger.Zero, true, term, k);
            Node remainder = new("%", "", BigInteger.Zero, true, term, k);
            Node product = new("*", "", BigInteger.Zero, true, k, quotient);
            Node sum = new("+", "", BigInteger.Zero, true, product, remainder);
            return Node.Make("and", Node.Make("=", term, sum),
                Node.Make("and", Node.Make("<", remainder, magnitude),
                    Node.Make("and", Node.Make("<", negativeMagnitude, remainder),
                        Node.Make("and",
                            Node.Make("implies", Node.Make("<=", zero, term), Node.Make("<=", zero, remainder)),
                            Node.Make("implies", Node.Make("<=", term, zero), Node.Make("<=", remainder, zero))))));
        }

        private static bool NegationRule(string rule, Node premise, Node result)
        {
            if (premise.Kind != "not")
            {
                return false;
            }
            Node inner = premise.Children[0];
            Node expected;
            switch (rule)
            {
                case "not-and" when inner.Kind == "and":
                    expected = Node.Make("or", Node.Make("not", inner.Children[0]), Node.Make("not", inner.Children[1]));
                    break;
                case "not-or" when inner.Kind == "or":
                    expected = Node.Make("and", Node.Make("not", inner.Children[0]), Node.Make("not", inner.Children[1]));
                    break;
                case "not-imp" when inner.Kind == "implies":
                    expected = Node.Make("and", inner.Children[0], Node.Make("not", inner.Children[1]));
                    break;
                case "not-forall" when inner.Kind == "forall":
                case "not-exists" when inner.Kind == "exists":
                    expected = new Node(inner.Kind == "forall" ? "exists" : "forall", inner.Name,
                        BigInteger.Zero, false, Node.Make("not", inner.Children[0]));
                    break;
                default:
                    return false;
            }
            return Node.Identical(result, expected);
        }
    }
}
