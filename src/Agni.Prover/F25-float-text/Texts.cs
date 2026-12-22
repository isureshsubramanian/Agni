using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int MostTextRequests = 240;

    private const int MostTextInstances = 240;

    private const int MostTextOrders = 24;

    private static readonly BigInteger CodePoints = 1114112;

    private int textNames;

    private static Term Zero => Term.Number(BigInteger.Zero);

    private static Term Length(Term text) => Term.Apply("tlen", [text]);

    private static Term Point(Term text, Term index) => Term.Apply("tat", [text, index]);

    private static Term Compared(Term a, Term b) => Term.Apply("tcmp", [a, b]);

    private static Term Plus(Term a, Term b) => Term.Exact(TermKind.Add, a, b);

    private static Term Minus(Term a, Term b) => Term.Exact(TermKind.Subtract, a, b);

    private static Formula Inside(Term index, Term length) =>
        Formula.And(Formula.AtMost(Zero, index), Formula.Below(index, length));

    private static Formula All(params Formula[] parts)
    {
        Formula result = parts[^1];
        for (int k = parts.Length - 2; k >= 0; k--)
        {
            result = Formula.And(parts[k], result);
        }

        return result;
    }

    private string NewTextName()
    {
        string name;
        do
        {
            textNames++;
            name = "I" + textNames.ToString(CultureInfo.InvariantCulture);
        }
        while (taken.Contains(name));

        taken.Add(name);
        return name;
    }

    private bool TextFacts(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        bool any = false;
        List<Term> ground = [.. branch.Ground.Values];
        var inner = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (Term term in ground)
        {
            if (term.Kind == TermKind.Apply && term.Head is "tcat" or "tone" && WrittenPoints(term) is not null)
            {
                foreach (Term part in term.Args.SelectMany(Logic.SubTerms))
                {
                    inner.Add(part.Text);
                }
            }
            else
            {
                foreach (Term argument in term.Args)
                {
                    used.Add(argument.Text);
                }
            }
        }

        foreach (Term term in ground)
        {
            if (term.Kind != TermKind.Apply || (inner.Contains(term.Text) && !used.Contains(term.Text)))
            {
                continue;
            }

            if (term.Head is "tcat" or "tone" && WrittenPoints(term) is { } points)
            {
                any |= TextEval(branch, queue, term, points);
                continue;
            }

            switch (term.Head, term.Args.Count)
            {
                case ("tlen", 1) when term.Args[0].Equals(Zero):
                    any |= TextConstant(branch, queue, term, BigInteger.Zero);
                    break;
                case ("tlen", 1) or ("tat", 2):
                    any |= TextBasic(branch, queue, term.Args[0]);
                    break;
                case ("tcat", 2):
                    any |= TextBasic(branch, queue, term.Args[0]);
                    any |= TextBasic(branch, queue, term.Args[1]);
                    any |= TextJoin(branch, queue, term.Args[0], term.Args[1]);
                    break;
                case ("tsub", 3) when term.Args[1].Equals(Zero)
                    && term.Args[2] is { Kind: TermKind.Apply, Head: "tlen" } size
                    && WrittenPoints(term.Args[0]) is { } whole && WrittenPoints(size.Args[0]) is { } prefix:
                    any |= TextConstant(branch, queue, term, TextCode(whole.Take(prefix.Count)));
                    break;
                case ("tsub", 3):
                    any |= TextBasic(branch, queue, term.Args[0]);
                    any |= TextPart(branch, queue, term.Args[0], term.Args[1], term.Args[2]);
                    break;
                case ("tone", 1):
                    any |= TextCharacter(branch, queue, term.Args[0]);
                    break;
                case ("tcmp", 2):
                    any |= TextOrder(branch, queue, term.Args[0], term.Args[1]);
                    break;
                default:
                    break;
            }
        }

        any |= TextTransitive(branch, queue, ground);
        any |= TextSamePoints(branch, queue, ground);
        any |= TextSameOrders(branch, queue, ground);
        any |= TextInstances(branch, queue, ground);
        any |= TextWitnesses(branch, queue);
        return any || TextDeferred(branch, queue);
    }

    private const int MostSamePoints = 120;

    private static string? IndexForm(Term term)
    {
        var parts = new SortedDictionary<string, BigInteger>(StringComparer.Ordinal);
        BigInteger constant = BigInteger.Zero;
        if (!Collect(term, BigInteger.One))
        {
            return null;
        }

        return constant.ToString(CultureInfo.InvariantCulture) + string.Concat(parts.Where(static p => !p.Value.IsZero)
            .Select(static p => "|" + p.Value.ToString(CultureInfo.InvariantCulture) + "*" + p.Key));

        bool Collect(Term t, BigInteger factor)
        {
            switch (t.Kind)
            {
                case TermKind.Number:
                    constant += factor * t.Value;
                    return true;
                case TermKind.Add:
                    return Collect(t.Args[0], factor) && Collect(t.Args[1], factor);
                case TermKind.Subtract:
                    return Collect(t.Args[0], factor) && Collect(t.Args[1], -factor);
                case TermKind.Multiply when t.Args[0].IsNumber:
                    return Collect(t.Args[1], factor * t.Args[0].Value);
                case TermKind.Multiply when t.Args[1].IsNumber:
                    return Collect(t.Args[0], factor * t.Args[1].Value);
                case TermKind.Name or TermKind.Apply:
                    parts[t.Text] = parts.GetValueOrDefault(t.Text) + factor;
                    return true;
                default:
                    return false;
            }
        }
    }

    private static string PointKey(Term point) => point.Args[0].Text + "@" + (IndexForm(point.Args[1]) ?? point.Args[1].Text);

    private bool TextSamePoints(Branch branch, Queue<(int Step, Formula Fact)> queue, List<Term> ground)
    {
        var first = new Dictionary<string, Term>(StringComparer.Ordinal);
        bool any = false;
        foreach (Term point in ground.Where(static t => t.Kind == TermKind.Apply && t.Head == "tat" && t.Args.Count == 2).OrderBy(static t => t.Text.Length))
        {
            string key = PointKey(point);
            if (!first.TryGetValue(key, out Term? known))
            {
                first.Add(key, point);
                continue;
            }

            Formula target = Formula.Equal(known, point);
            if (branch.TextSame >= MostSamePoints || branch.Seen.ContainsKey(target.Text) || !branch.TextRequests.Add("same " + target.Text))
            {
                continue;
            }

            branch.TextSame++;
            int equal = SameIndex(known.Args[1], point.Args[1]);
            Formula same = Formula.Equal(known, known);
            int reflexive = writer.Add("refl", string.Empty, same);
            queue.Enqueue((writer.Add("subst", CertificateWriter.Ref(equal) + " " + CertificateWriter.Ref(reflexive), target), target));
            any = true;
        }

        return any;
    }

    private bool TextSameOrders(Branch branch, Queue<(int Step, Formula Fact)> queue, List<Term> ground)
    {
        var orders = ground.Where(static t => t.Kind == TermKind.Apply && t.Head == "tcmp" && t.Args.Count == 2).Take(MostTextOrders).ToList();
        for (int i = 0; i < orders.Count; i++)
        {
            for (int j = i + 1; j < orders.Count; j++)
            {
                Term first = orders[i];
                Term second = orders[j];
                Formula target = Formula.Equal(first, second);
                string key = "same " + target.Text + "@" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture);
                if (first.Args[0].Equals(second.Args[0]) || first.Args[1].Equals(second.Args[1])
                    || branch.Seen.ContainsKey(target.Text) || branch.TextSame >= MostSamePoints || !branch.TextRequests.Add(key))
                {
                    continue;
                }

                branch.TextSame++;
                if (!Entailed(branch, first.Args[0], second.Args[0]) || !Entailed(branch, second.Args[0], first.Args[0])
                    || !Entailed(branch, first.Args[1], second.Args[1]) || !Entailed(branch, second.Args[1], first.Args[1]))
                {
                    continue;
                }

                int left = DeriveEqual(branch, first.Args[0], second.Args[0]);
                int right = DeriveEqual(branch, first.Args[1], second.Args[1]);
                int reflexive = writer.Add("refl", string.Empty, Formula.Equal(first, first));
                Term half = Compared(second.Args[0], first.Args[1]);
                Formula middle = Formula.Equal(first, half);
                int step = writer.Add("subst", CertificateWriter.Ref(left) + " " + CertificateWriter.Ref(reflexive), middle);
                queue.Enqueue((writer.Add("subst", CertificateWriter.Ref(right) + " " + CertificateWriter.Ref(step), target), target));
                return true;
            }
        }

        return false;
    }

    private int SameIndex(Term a, Term b)
    {
        Formula equal = Formula.Equal(a, b);
        Formula below = Formula.Below(a, b);
        Formula above = Formula.Below(b, a);
        int denied = writer.Add("assume", string.Empty, Formula.Not(equal));
        int split = writer.Add("neq", CertificateWriter.Ref(denied), Formula.Or(below, above));
        int first = writer.Add("assume", string.Empty, below);
        int firstFalse = new Elimination(writer, products).Refute([(first, below)])
            ?? throw new OutOfBudget("the whole-number search could not repeat an equality it had found");
        int notBelow = writer.Add("close", CertificateWriter.Ref(first) + " " + CertificateWriter.Ref(firstFalse), Formula.Not(below));
        int second = writer.Add("or-elim", CertificateWriter.Ref(split) + " " + CertificateWriter.Ref(notBelow), above);
        int secondFalse = new Elimination(writer, products).Refute([(second, above)])
            ?? throw new OutOfBudget("the whole-number search could not repeat an equality it had found");
        int notNot = writer.Add("close", CertificateWriter.Ref(denied) + " " + CertificateWriter.Ref(secondFalse), Formula.Not(Formula.Not(equal)));
        return writer.Add("notnot", CertificateWriter.Ref(notNot), equal);
    }

    private bool TextRequest(Branch branch, Queue<(int Step, Formula Fact)> queue, string rule, string arguments, Formula fact)
    {
        if (branch.TextRequests.Count >= MostTextRequests || !branch.TextRequests.Add(rule + " " + arguments))
        {
            return false;
        }

        queue.Enqueue((writer.Add(rule, arguments, fact), fact));
        return true;
    }

    private const int MostWrittenPoints = 600;

    private static List<int>? WrittenPoints(Term text)
    {
        var points = new List<int>();
        foreach (Term piece in Pieces(text))
        {
            if (piece.Kind != TermKind.Apply || piece.Head != "tone" || piece.Args.Count != 1 || !piece.Args[0].IsNumber
                || piece.Args[0].Value < 0 || piece.Args[0].Value >= CodePoints || points.Count >= MostWrittenPoints)
            {
                return null;
            }

            points.Add((int)piece.Args[0].Value);
        }

        return points;
    }

    private bool TextEval(Branch branch, Queue<(int Step, Formula Fact)> queue, Term text, List<int> points)
    {
        bool any = TextConstant(branch, queue, text, TextCode(points));
        return TextConstant(branch, queue, Length(text), points.Count) || any;
    }

    private bool TextConstant(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term, BigInteger value) =>
        TextRequest(branch, queue, "eval", term.Text, Formula.Equal(term, Term.Number(value)));

    private static BigInteger TextCode(IEnumerable<int> points)
    {
        BigInteger code = BigInteger.Zero;
        foreach (int point in points.Reverse())
        {
            code = (code * CodePoints) + point + 1;
        }

        return code;
    }

    private static bool Written(Term text) => text.IsNumber || (text.Kind == TermKind.Apply && text.Head is "tcat" or "tone" && WrittenPoints(text) is not null);

    private bool TextBasic(Branch branch, Queue<(int Step, Formula Fact)> queue, Term text)
    {
        if (Written(text) || branch.TextRequests.Contains("tbasic " + text.Text) || branch.TextRequests.Count >= MostTextRequests)
        {
            return false;
        }

        string i = NewTextName();
        Term index = Term.Name(i);
        Term length = Length(text);
        Term at = Point(text, index);
        Formula fact = All(
            Formula.AtMost(Zero, length),
            Formula.Implies(Formula.AtMost(text, Zero), Formula.Equal(length, Zero)),
            Formula.Implies(Formula.Below(Zero, text), Formula.AtMost(Term.Number(BigInteger.One), length)),
            Formula.Forall(i, Formula.Implies(Inside(index, length), Formula.And(Formula.AtMost(Zero, at), Formula.Below(at, Term.Number(CodePoints))))),
            Formula.Forall(i, Formula.Implies(Formula.Or(Formula.Below(index, Zero), Formula.AtMost(length, index)), Formula.Equal(at, Term.Number(BigInteger.MinusOne)))));
        branch.TextRequests.Add("tbasic " + text.Text);
        int step = writer.Add("tbasic", text.Text + " " + i, fact);
        Formula rest = fact;
        for (int k = 0; k < 3; k++)
        {
            queue.Enqueue((writer.Add("and-elim", CertificateWriter.Ref(step), rest.A), rest.A));
            step = writer.Add("and-elim", CertificateWriter.Ref(step), rest.B);
            rest = rest.B;
        }

        return true;
    }

    private bool TextJoin(Branch branch, Queue<(int Step, Formula Fact)> queue, Term a, Term b)
    {
        string key = "tjoin " + a.Text + " " + b.Text;
        if (branch.TextRequests.Contains(key) || branch.TextRequests.Count >= MostTextRequests)
        {
            return false;
        }

        string i = NewTextName();
        Term index = Term.Name(i);
        Term joined = Term.Apply("tcat", [a, b]);
        Formula fact = All(
            Formula.AtMost(Zero, joined),
            Formula.Equal(Length(joined), Plus(Length(a), Length(b))),
            Formula.Forall(i, Formula.Implies(Inside(index, Length(a)), Formula.Equal(Point(joined, index), Point(a, index)))),
            Formula.Forall(i, Formula.Implies(Inside(index, Length(b)), Formula.Equal(Point(joined, Plus(Length(a), index)), Point(b, index)))));
        branch.TextRequests.Add(key);
        queue.Enqueue((writer.Add("tjoin", a.Text + " " + b.Text + " " + i, fact), fact));
        return true;
    }

    private bool TextPart(Branch branch, Queue<(int Step, Formula Fact)> queue, Term text, Term from, Term to)
    {
        string key = "tpart " + text.Text + " " + from.Text + " " + to.Text;
        if (branch.TextRequests.Contains(key) || branch.TextRequests.Count >= MostTextRequests)
        {
            return false;
        }

        string i = NewTextName();
        Term index = Term.Name(i);
        Term part = Term.Apply("tsub", [text, from, to]);
        Term size = Minus(to, from);
        Formula guard = All(Formula.AtMost(Zero, from), Formula.AtMost(from, to), Formula.AtMost(to, Length(text)));
        Formula body = All(
            Formula.AtMost(Zero, part),
            Formula.Equal(Length(part), size),
            Formula.Forall(i, Formula.Implies(Inside(index, size), Formula.Equal(Point(part, index), Point(text, Plus(from, index))))));
        Formula fact = Formula.Implies(guard, body);
        branch.TextRequests.Add(key);
        queue.Enqueue((writer.Add("tpart", text.Text + " " + from.Text + " " + to.Text + " " + i, fact), fact));
        return true;
    }

    private bool TextCharacter(Branch branch, Queue<(int Step, Formula Fact)> queue, Term c)
    {
        Term one = Term.Apply("tone", [c]);
        Formula guard = Formula.And(Formula.AtMost(Zero, c), Formula.Below(c, Term.Number(CodePoints)));
        Formula body = All(Formula.Below(Zero, one), Formula.Equal(Length(one), Term.Number(BigInteger.One)), Formula.Equal(Point(one, Zero), c));
        return TextRequest(branch, queue, "tchar", c.Text, Formula.Implies(guard, body));
    }

    private bool TextOrder(Branch branch, Queue<(int Step, Formula Fact)> queue, Term a, Term b)
    {
        if (branch.TextRequests.Contains("tord " + b.Text + " " + a.Text))
        {
            return false;
        }

        Term ab = Compared(a, b);
        Formula fact = All(
            Formula.AtMost(Term.Number(BigInteger.MinusOne), ab),
            Formula.AtMost(ab, Term.Number(BigInteger.One)),
            Formula.Equal(ab, Minus(Zero, Compared(b, a))),
            Formula.Implies(Formula.Equal(a, b), Formula.Equal(ab, Zero)),
            Formula.Implies(All(Formula.AtMost(Zero, a), Formula.AtMost(Zero, b), Formula.Equal(ab, Zero)), Formula.Equal(a, b)));
        return TextRequest(branch, queue, "tord", a.Text + " " + b.Text, fact);
    }

    private bool TextTransitive(Branch branch, Queue<(int Step, Formula Fact)> queue, List<Term> ground)
    {
        var orders = ground.Where(static t => t.Kind == TermKind.Apply && t.Head == "tcmp" && t.Args.Count == 2).Take(MostTextOrders).ToList();
        bool any = false;
        foreach (Term first in orders)
        {
            foreach (Term second in orders)
            {
                if (ReferenceEquals(first, second) || !first.Args[1].Equals(second.Args[0]) || first.Args[0].Equals(second.Args[1]))
                {
                    continue;
                }

                Term a = first.Args[0];
                Term b = first.Args[1];
                Term c = second.Args[1];
                Formula fact = Formula.Implies(
                    Formula.And(Formula.AtMost(Compared(a, b), Zero), Formula.AtMost(Compared(b, c), Zero)),
                    Formula.AtMost(Compared(a, c), Zero));
                any |= TextRequest(branch, queue, "ttrans", a.Text + " " + b.Text + " " + c.Text, fact);
            }
        }

        return any;
    }

    private bool TextEquality(Branch branch, Queue<(int Step, Formula Fact)> queue, Formula equal)
    {
        Term a = equal.Left;
        Term b = equal.Right;
        if ((!IsText(branch, a) && !IsText(branch, b)) || !TextOperand(a) || !TextOperand(b)
            || branch.TextRequests.Contains("text " + b.Text + " " + a.Text) || branch.TextRequests.Count >= MostTextRequests)
        {
            return false;
        }

        string key = "text " + a.Text + " " + b.Text;
        if (!branch.TextRequests.Add(key))
        {
            return false;
        }

        string i = NewTextName();
        Term index = Term.Name(i);
        Formula same = Formula.Forall(i, Formula.Implies(Inside(index, Length(a)), Formula.Equal(Point(a, index), Point(b, index))));
        Formula guard = All(Formula.AtMost(Zero, a), Formula.AtMost(Zero, b), Formula.Equal(Length(a), Length(b)), same);
        Formula fact = Formula.Implies(guard, Formula.Equal(a, b));
        int step = writer.Add("text", a.Text + " " + b.Text + " " + i, fact);
        Formula split = Formula.Or(Formula.Not(guard), Formula.Equal(a, b));
        branch.Seen.TryAdd(fact.Text, step);
        queue.Enqueue((writer.Add("imp-or", CertificateWriter.Ref(step), split), split));
        return true;
    }

    private bool TextDeferred(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        if (branch.TextLater.Count == 0)
        {
            return false;
        }

        foreach ((int step, Formula equal) in branch.TextLater)
        {
            Push(queue, "neq", step, Formula.Or(Formula.Below(equal.Left, equal.Right), Formula.Below(equal.Right, equal.Left)));
        }

        branch.TextLater.Clear();
        return true;
    }

    private static string InstanceKey(int step, Formula universal, Term value)
    {
        string at = step.ToString(CultureInfo.InvariantCulture) + "|";
        return Logic.TermsOf(universal).Any(static t => t.Kind == TermKind.Apply && t.Head == "tat") && IndexForm(value) is { } form
            ? at + "~" + form
            : at + value.Text;
    }

    private static bool TextOperand(Term term) =>
        term.Kind == TermKind.Name || term.IsNumber || (term.Kind == TermKind.Apply && term.Head is "tcat" or "tsub" or "tone" or "at");

    private static bool IsText(Branch branch, Term term)
    {
        if (term.Kind == TermKind.Apply && term.Head is "tcat" or "tsub" or "tone")
        {
            return true;
        }

        if (term.IsNumber)
        {
            return false;
        }

        foreach (Term known in branch.Ground.Values)
        {
            bool found = (known.Head, known.Args.Count) switch
            {
                ("tlen", 1) or ("tat", 2) or ("tsub", 3) => known.Args[0].Equals(term),
                ("tcat", 2) or ("tcmp", 2) => known.Args[0].Equals(term) || known.Args[1].Equals(term),
                _ => false,
            };
            if (found)
            {
                return true;
            }
        }

        return false;
    }

    private bool TextInstances(Branch branch, Queue<(int Step, Formula Fact)> queue, List<Term> ground)
    {
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var points = ground.Where(static t => t.Kind == TermKind.Apply && t.Head == "tat" && t.Args.Count == 2)
            .OrderBy(static t => t.Text.Length)
            .Where(t => seenKeys.Add(PointKey(t)))
            .ToList();
        if (points.Count == 0)
        {
            return false;
        }

        bool any = false;
        foreach ((int step, Formula universal) in branch.Universals.ToList())
        {
            foreach ((Term text, Term? offset) in ShiftedPoints(universal.A, universal.Head))
            {
                foreach (Term point in points)
                {
                    if (!point.Args[0].Equals(text) || branch.TextShifted.Contains(point.Text))
                    {
                        continue;
                    }

                    Term value = offset is null ? point.Args[1] : Minus(point.Args[1], offset);
                    if (branch.TextInstances >= MostTextInstances
                        || !branch.Instances.Add(InstanceKey(step, universal, value)))
                    {
                        continue;
                    }

                    branch.TextInstances++;
                    Formula instance = Substitution.Replace(universal.A, universal.Head, value);
                    if (offset is not null)
                    {
                        foreach (Term made in Logic.TermsOf(instance).Where(static t => t.Kind == TermKind.Apply && t.Head == "tat"))
                        {
                            if (!branch.Ground.ContainsKey(made.Text))
                            {
                                branch.TextShifted.Add(made.Text);
                            }
                        }
                    }

                    queue.Enqueue((writer.Add("inst", CertificateWriter.Ref(step) + " " + value.Text, instance), instance));
                    any = true;
                }
            }
        }

        return any;
    }

    private static List<(Term Text, Term? Offset)> ShiftedPoints(Formula body, string name)
    {
        var found = new List<(Term, Term?)>();
        var names = new HashSet<string>(StringComparer.Ordinal) { name };
        foreach (Term term in Logic.TermsOf(body))
        {
            if (term.Kind != TermKind.Apply || term.Head != "tat" || term.Args.Count != 2 || Substitution.Mentions(term.Args[0], names))
            {
                continue;
            }

            Term index = term.Args[1];
            Term? offset = null;
            if (index.Kind == TermKind.Name && index.Head == name)
            {
                offset = null;
            }
            else if (index.Kind == TermKind.Add && index.Args[1].Kind == TermKind.Name && index.Args[1].Head == name && !Substitution.Mentions(index.Args[0], names))
            {
                offset = index.Args[0];
            }
            else
            {
                continue;
            }

            if (!found.Exists(f => f.Item1.Equals(term.Args[0]) && Equals(f.Item2, offset)))
            {
                found.Add((term.Args[0], offset));
            }
        }

        return found;
    }

    private bool TextWitnesses(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        bool any = false;
        foreach ((int step, Formula universal) in branch.Universals.ToList())
        {
            if (universal.A.Kind != FormulaKind.Not || ContainsShape(universal.A.A, universal.Head) is not (Term whole, Term part))
            {
                continue;
            }

            foreach (Term start in Positions(whole, part))
            {
                if (branch.TextInstances >= MostTextInstances
                    || !branch.Instances.Add(step.ToString(CultureInfo.InvariantCulture) + "|" + start.Text))
                {
                    continue;
                }

                branch.TextInstances++;
                Formula instance = Substitution.Replace(universal.A, universal.Head, start);
                queue.Enqueue((writer.Add("inst", CertificateWriter.Ref(step) + " " + start.Text, instance), instance));
                any = true;
            }
        }

        return any;
    }

    private static (Term Whole, Term Part)? ContainsShape(Formula body, string name)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { name };
        foreach (Term term in Logic.TermsOf(body))
        {
            if (term.Kind == TermKind.Apply && term.Head == "tsub" && term.Args.Count == 3
                && term.Args[1].Kind == TermKind.Name && term.Args[1].Head == name
                && term.Args[2].Kind == TermKind.Add && term.Args[2].Args[0].Equals(term.Args[1])
                && term.Args[2].Args[1] is { Kind: TermKind.Apply, Head: "tlen" } size
                && !Substitution.Mentions(term.Args[0], names) && !Substitution.Mentions(size, names))
            {
                return (term.Args[0], size.Args[0]);
            }
        }

        return null;
    }

    private static List<Term> Positions(Term whole, Term part)
    {
        List<Term> pieces = Pieces(whole);
        List<Term> wanted = Pieces(part);
        var found = new List<Term>();
        for (int from = 0; from + wanted.Count <= pieces.Count && found.Count < 4; from++)
        {
            bool same = true;
            for (int k = 0; k < wanted.Count && same; k++)
            {
                same = pieces[from + k].Equals(wanted[k]);
            }

            if (!same)
            {
                continue;
            }

            Term? start = null;
            int characters = 0;
            for (int k = 0; k < from; k++)
            {
                if (pieces[k] is { Kind: TermKind.Apply, Head: "tone" })
                {
                    characters++;
                    continue;
                }

                start = start is null ? Length(pieces[k]) : Plus(start, Length(pieces[k]));
            }

            Term counted = Term.Number(characters);
            start = start is null ? counted : characters == 0 ? start : Plus(counted, start);

            found.Add(start);
        }

        return found;
    }

    private static List<Term> Pieces(Term text)
    {
        var pieces = new List<Term>();
        var stack = new Stack<Term>([text]);
        while (stack.Count > 0)
        {
            Term next = stack.Pop();
            if (next.Kind == TermKind.Apply && next.Head == "tcat" && next.Args.Count == 2)
            {
                stack.Push(next.Args[1]);
                stack.Push(next.Args[0]);
            }
            else if (!(next.IsNumber && next.Value.IsZero))
            {
                pieces.Add(next);
            }
        }

        return pieces;
    }
}
