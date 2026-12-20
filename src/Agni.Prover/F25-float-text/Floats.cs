using System.Globalization;
using System.Numerics;

namespace Agni.Prover;

internal sealed class FloatOrigin
{
    private FloatOrigin(List<Term> patterns, List<Term> operations, List<Term> conversions, List<Term> closed)
    {
        Patterns = patterns;
        Operations = operations;
        Conversions = conversions;
        Closed = closed;
    }

    public const int MostTerms = 24;

    public IReadOnlyList<Term> Patterns { get; }

    public IReadOnlyList<Term> Operations { get; }

    public IReadOnlyList<Term> Conversions { get; }

    public IReadOnlyList<Term> Closed { get; }

    public bool IsEmpty => Patterns.Count == 0 && Operations.Count == 0 && Conversions.Count == 0 && Closed.Count == 0;

    public static FloatOrigin? Of(IEnumerable<Formula> formulas)
    {
        var all = new Dictionary<string, Term>(StringComparer.Ordinal);
        foreach (Formula formula in formulas)
        {
            foreach (Term term in Logic.TermsOf(formula).SelectMany(Logic.SubTerms))
            {
                if (FloatRuleFacts.IsFloatHead(term))
                {
                    all.TryAdd(term.Text, term);
                }
            }
        }

        if (all.Count == 0)
        {
            return null;
        }

        var patterns = new Dictionary<string, Term>(StringComparer.Ordinal);
        var operations = new Dictionary<string, Term>(StringComparer.Ordinal);
        var conversions = new Dictionary<string, Term>(StringComparer.Ordinal);
        var closed = new Dictionary<string, Term>(StringComparer.Ordinal);
        foreach (Term term in all.Values.OrderBy(static t => t.Text.Length).ThenBy(static t => t.Text, StringComparer.Ordinal))
        {
            if (!Logic.SubTerms(term).Any(static t => t.Kind == TermKind.Name))
            {
                if (term.Kind == TermKind.Apply)
                {
                    closed.TryAdd(term.Text, term);
                }

                continue;
            }

            if (FloatRuleFacts.IsValue(term))
            {
                AddPattern(patterns, term.Args[0]);
            }
            else if (FloatRuleFacts.IsOperation(term))
            {
                operations.TryAdd(term.Text, term);
                AddPattern(patterns, term);
                AddPattern(patterns, term.Args[0]);
                AddPattern(patterns, term.Args[1]);
            }
            else if (FloatRuleFacts.IsFromWhole(term))
            {
                operations.TryAdd(term.Text, term);
                AddPattern(patterns, term);
                conversions.TryAdd(term.Args[0].Text, term.Args[0]);
            }
            else if (FloatRuleFacts.IsToWhole(term))
            {
                AddPattern(patterns, term.Args[0]);
                conversions.TryAdd(term.Args[0].Text, term.Args[0]);
            }
            else if (FloatRuleFacts.IsNegation(term))
            {
                AddPattern(patterns, term);
                AddPattern(patterns, term.Args[0]);
            }
        }

        return new FloatOrigin(
            [.. patterns.Values.Take(MostTerms)],
            [.. operations.Values.Take(MostTerms)],
            [.. conversions.Values.Take(MostTerms)],
            [.. closed.Values.Take(MostTerms)]);
    }

    private static void AddPattern(Dictionary<string, Term> patterns, Term term)
    {
        if (!term.IsNumber)
        {
            patterns.TryAdd(term.Text, term);
        }
    }
}

internal sealed partial class Refuter
{
    private const int MostFloatChecks = 30_000;

    private const int MostFloatRequests = 4_000;

    private const int MostNearCandidates = 16;

    private int floatChecks;

    private readonly Dictionary<string, bool> impossibleCache = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (LinearForm Form, bool Equality)?> literalForms = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Term> boundAtoms = new(StringComparer.Ordinal);

    private Dictionary<string, (BigInteger? Low, BigInteger? High)> bounds = new(StringComparer.Ordinal);

    private bool searching;

    private readonly Dictionary<string, string[]> literalAtoms = new(StringComparer.Ordinal);

    private int floatRequests;

    public FloatOrigin? Floats { get; set; }

    private bool FloatFacts(Branch branch, Queue<(int Step, Formula Fact)> queue, bool definite)
    {
        if (Floats is not { IsEmpty: false } origin || floatRequests >= MostFloatRequests)
        {
            return false;
        }

        string key = (definite ? "floats-definite|" : "floats|") + branch.Seen.Count.ToString(CultureInfo.InvariantCulture) + "|" + branch.Choices.Count.ToString(CultureInfo.InvariantCulture);
        if (!branch.Tried.Add(key))
        {
            return false;
        }

        return FloatFactsInner(branch, queue, origin, definite);
    }

    private bool FloatFactsInner(Branch branch, Queue<(int Step, Formula Fact)> queue, FloatOrigin origin, bool definite)
    {
        bounds = Bounds(branch);
        searching = !definite;
        for (int i = 0; i < branch.Choices.Count; i++)
        {
            (int step, Formula choice) = branch.Choices[i];
            Formula? refuted = Decide(branch, choice.A) == false ? choice.A : Decide(branch, choice.B) == false ? choice.B : null;
            if (refuted is null)
            {
                continue;
            }

            branch.Choices.RemoveAt(i);
            int denied = ProveFloat(branch, Formula.Not(refuted));
            Formula other = ReferenceEquals(refuted, choice.A) ? choice.B : choice.A;
            queue.Enqueue((writer.Add("or-elim", CertificateWriter.Ref(step) + " " + CertificateWriter.Ref(denied), other), other));
            return true;
        }

        bool progress = false;
        foreach (Term term in origin.Closed)
        {
            progress |= EvalFloat(branch, queue, term);
        }

        foreach (Term operation in origin.Operations)
        {
            if (FloatRuleFacts.IsOperation(operation))
            {
                progress |= FloatRequest(branch, queue, "fspecial", operation.Text, FloatRuleFacts.Special(operation), definite);
            }
        }

        foreach (Term pattern in origin.Patterns)
        {
            progress |= FloatRequest(branch, queue, "fkind", pattern.Text, FloatRuleFacts.Kind(pattern), definite);
        }

        foreach (Term operation in origin.Operations)
        {
            if (FloatRuleFacts.IsExact(operation))
            {
                progress |= FloatRequest(branch, queue, "fround", operation.Text, FloatRuleFacts.Round(operation), definite);
            }
        }

        foreach (Term converted in origin.Conversions)
        {
            progress |= FloatRequest(branch, queue, "fconv", converted.Text, FloatRuleFacts.Conversions(converted), definite);
        }

        foreach ((string rule, string arguments, Formula fact) in Comparisons(branch, origin))
        {
            progress |= FloatRequest(branch, queue, rule, arguments, fact, definite);
        }

        return progress;
    }

    private bool EvalFloat(Branch branch, Queue<(int Step, Formula Fact)> queue, Term term)
    {
        if (FloatRuleFacts.Evaluate(term) is not { } value)
        {
            return false;
        }

        Formula fact = Formula.Equal(term, Term.Number(value));
        if (branch.Seen.ContainsKey(fact.Text))
        {
            return false;
        }

        queue.Enqueue((writer.Add("eval", term.Text, fact), fact));
        return true;
    }

    private static List<(string Rule, string Arguments, Formula Fact)> Comparisons(Branch branch, FloatOrigin origin)
    {
        var exact = new HashSet<string>(origin.Operations.Where(FloatRuleFacts.IsExact).Select(static t => t.Text), StringComparer.Ordinal);
        var found = new List<(string, string, Formula)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int written = 0;
        int named = 0;
        bool Room(bool constant) => constant ? written < MostNearCandidates : named < MostNearCandidates;
        void Count(bool constant)
        {
            if (constant)
            {
                written++;
            }
            else
            {
                named++;
            }
        }

        void Near(Term r, Term c, int k, int side)
        {
            string arguments = FloatRuleFacts.NearArguments(r, c, k, side);
            if (Room(c.IsNumber) && seen.Add("fnear|" + arguments))
            {
                Count(c.IsNumber);
                found.Add(("fnear", arguments, FloatRuleFacts.Near(r, c, k, side)));
            }
        }

        void Mono(Term r, Term r2)
        {
            string arguments = r.Text + " " + r2.Text;
            if (Room(constant: false) && seen.Add("fmono|" + arguments))
            {
                Count(constant: false);
                found.Add(("fmono", arguments, FloatRuleFacts.Monotone(r, r2)));
            }
        }

        void Bound(Term r, Term other, int side)
        {
            if (NearTarget(other) is not { } c)
            {
                return;
            }

            Near(r, c, 0, side);
            foreach (Term inner in r.Args)
            {
                if (exact.Contains(inner.Text) && inner.Kind == TermKind.Apply && inner.Args.Count == 2)
                {
                    Near(inner, c, 1, side);
                }
            }
        }

        foreach ((_, Formula fact) in branch.Literals)
        {
            Formula atom = fact.Kind == FormulaKind.Not ? fact.A : fact;
            if (atom.Kind is not (FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal))
            {
                continue;
            }

            Term left = atom.Left;
            Term right = atom.Right;
            Term? r1 = OperationOf(left, exact);
            Term? r2 = OperationOf(right, exact);
            if (r1 is not null && r2 is not null && string.Equals(r1.Head, r2.Head, StringComparison.Ordinal))
            {
                Mono(r1, r2);
                Mono(r2, r1);
                continue;
            }

            if (r1 is not null)
            {
                Bound(r1, right, 1);
                Bound(r1, right, -1);
            }

            if (r2 is not null)
            {
                Bound(r2, left, 1);
                Bound(r2, left, -1);
            }
        }

        return found;
    }

    private static Term? OperationOf(Term side, HashSet<string> exact) =>
        FloatRuleFacts.IsValue(side) && exact.Contains(side.Args[0].Text) ? side.Args[0] : null;

    private static Term? NearTarget(Term other)
    {
        if (other.IsNumber)
        {
            return FloatRuleFacts.PatternOf(other.Value) is long pattern ? Term.Number(pattern) : null;
        }

        return FloatRuleFacts.IsValue(other) ? other.Args[0] : null;
    }

    private bool FloatRequest(Branch branch, Queue<(int Step, Formula Fact)> queue, string rule, string arguments, Formula fact, bool definite)
    {
        floatRequests++;
        Dictionary<string, BigInteger> constants = ConstantValues(fact);
        Formula used = constants.Count == 0 ? fact : Replace(fact, constants);
        var plan = new List<(string Path, Formula Part, FloatUse Use, object? Inner)>();
        Plan(branch, used, string.Empty, plan, definite);
        if (plan.Count == 0)
        {
            return false;
        }

        int step = writer.Add(rule, arguments, fact);
        Formula current = fact;
        foreach ((string text, BigInteger value) in constants.OrderBy(static c => c.Key, StringComparer.Ordinal))
        {
            Term constant = Term.Apply(FloatRuleFacts.Value, [Term.Number(BigInteger.Parse(text[6..^1], CultureInfo.InvariantCulture))]);
            Formula equal = Formula.Equal(constant, Term.Number(value));
            int evaluated = writer.Add("eval", constant.Text, equal);
            Formula replaced = Replace(current, new Dictionary<string, BigInteger>(StringComparer.Ordinal) { [text] = value });
            step = writer.Add("subst", CertificateWriter.Ref(evaluated) + " " + CertificateWriter.Ref(step), replaced);
            current = replaced;
        }

        Execute(branch, queue, step, used, plan);
        return true;
    }

    private void Execute(Branch branch, Queue<(int Step, Formula Fact)> queue, int root, Formula rootFact, List<(string Path, Formula Part, FloatUse Use, object? Inner)> plan)
    {
        var steps = new Dictionary<string, (int Step, Formula Fact)>(StringComparer.Ordinal) { [string.Empty] = (root, rootFact) };
        foreach ((string path, Formula part, FloatUse use, object? inner) in plan)
        {
            int at = Reach(steps, path);
            switch (use)
            {
                case FloatUse.Fact:
                    Emit(queue, at, part);
                    break;
                case FloatUse.Premise:
                {
                    int shown = ProveFloat(branch, part.A);
                    int concluded = writer.Add("imp-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(shown), part.B);
                    Execute(branch, queue, concluded, part.B, (List<(string, Formula, FloatUse, object?)>)inner!);
                    break;
                }

                case FloatUse.Choice:
                    Choice(branch, queue, at, part);
                    break;
                case FloatUse.Tollens:
                    Tollens(branch, queue, at, part);
                    break;
                default:
                    Pruned(branch, queue, at, part);
                    break;
            }
        }
    }

    private enum FloatUse
    {
        Fact,
        Premise,
        Choice,
        Tollens,
        Disjunction,
    }

    private void Plan(Branch branch, Formula fact, string path, List<(string Path, Formula Part, FloatUse Use, object? Inner)> plan, bool definite)
    {
        if (branch.Seen.ContainsKey(fact.Text))
        {
            return;
        }

        switch (fact.Kind)
        {
            case FormulaKind.And:
                Plan(branch, fact.A, path + "a", plan, definite);
                Plan(branch, fact.B, path + "b", plan, definite);
                break;
            case FormulaKind.Implies:
            {
                if (branch.Seen.ContainsKey(fact.B.Text) || Decide(branch, fact.B) == true)
                {
                    return;
                }

                List<Formula> premises = Chain(fact.A);
                var open = new List<Formula>();
                foreach (Formula premise in premises)
                {
                    bool? holds = Decide(branch, premise);
                    if (holds == false)
                    {
                        return;
                    }

                    if (holds is null)
                    {
                        open.Add(premise);
                    }
                }

                if (open.Count == 0)
                {
                    var inner = new List<(string Path, Formula Part, FloatUse Use, object? Inner)>();
                    Plan(branch, fact.B, string.Empty, inner, definite);
                    if (inner.Count > 0)
                    {
                        plan.Add((path, fact, FloatUse.Premise, inner));
                    }
                }
                else if (Decide(branch, fact.B) == false && ProvableDenial(fact.B))
                {
                    if (!branch.Seen.ContainsKey(Formula.Not(Joined(open)).Text))
                    {
                        plan.Add((path, fact, FloatUse.Tollens, null));
                    }
                }
                else if (!definite && open.TrueForAll(static p => Atoms(p) is not null) && open.Sum(static p => Atoms(p)!.Count) <= MostAtoms)
                {
                    if (!branch.Seen.ContainsKey(Formula.Or(Formula.Not(Joined(open)), fact.B).Text))
                    {
                        plan.Add((path, fact, FloatUse.Choice, null));
                    }
                }

                break;
            }

            case FormulaKind.Or:
            {
                bool? left = Decide(branch, fact.A);
                bool? right = Decide(branch, fact.B);
                if (left == true || right == true || (FiniteOf(fact) is { } finite && FiniteByClass(branch, finite)))
                {
                    return;
                }

                if (FiniteOf(fact) is not null || (Atoms(fact.A) is not null && Atoms(fact.B) is not null))
                {
                    plan.Add((path, fact, FloatUse.Fact, null));
                    break;
                }

                Formula pruned = Prune(branch, fact);
                if (!definite || (!pruned.Equals(fact) && (pruned.Kind != FormulaKind.Or || (Atoms(pruned.A) is not null && Atoms(pruned.B) is not null))))
                {
                    plan.Add((path, fact, FloatUse.Disjunction, null));
                }

                break;
            }

            default:
                if (!Foreign(fact) && Decide(branch, fact) != true)
                {
                    plan.Add((path, fact, FloatUse.Fact, null));
                }

                break;
        }
    }

    private void Choice(Branch branch, Queue<(int Step, Formula Fact)> queue, int at, Formula implication)
    {
        List<Formula> premises = Chain(implication.A);
        var open = premises.Where(p => Decide(branch, p) is null).ToList();
        Formula remaining = open[^1];
        for (int i = open.Count - 2; i >= 0; i--)
        {
            remaining = Formula.And(open[i], remaining);
        }

        Formula wanted = Formula.Or(Formula.Not(remaining), implication.B);
        if (branch.Seen.ContainsKey(wanted.Text))
        {
            return;
        }

        if (open.Count == premises.Count)
        {
            queue.Enqueue((writer.Add("imp-or", CertificateWriter.Ref(at), wanted), wanted));
            return;
        }

        var shown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Formula premise in premises)
        {
            if (!open.Contains(premise) && !shown.ContainsKey(premise.Text))
            {
                shown.Add(premise.Text, ProveFloat(branch, premise));
            }
        }

        Formula denied = Formula.Not(wanted);
        int assumed = writer.Add("assume", string.Empty, denied);
        Formula pair = Formula.And(Formula.Not(Formula.Not(remaining)), Formula.Not(implication.B));
        int split = writer.Add("not-or", CertificateWriter.Ref(assumed), pair);
        int doubled = writer.Add("and-elim", CertificateWriter.Ref(split), pair.A);
        int rest = writer.Add("notnot", CertificateWriter.Ref(doubled), remaining);
        int notConclusion = writer.Add("and-elim", CertificateWriter.Ref(split), pair.B);
        var restSteps = new Dictionary<string, (int Step, Formula Fact)>(StringComparer.Ordinal) { [string.Empty] = (rest, remaining) };
        for (int i = 0; i < open.Count; i++)
        {
            string path = new string('b', i) + (i == open.Count - 1 ? string.Empty : "a");
            shown[open[i].Text] = Reach(restSteps, path);
        }

        int premiseStep = Build(implication.A, shown);
        int concluded = writer.Add("imp-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(premiseStep), implication.B);
        int contradiction = writer.Add("contra", CertificateWriter.Ref(concluded) + " " + CertificateWriter.Ref(notConclusion), Formula.False);
        int closed = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(denied));
        queue.Enqueue((writer.Add("notnot", CertificateWriter.Ref(closed), wanted), wanted));
    }

    private int Build(Formula premise, Dictionary<string, int> shown)
    {
        if (shown.TryGetValue(premise.Text, out int step))
        {
            return step;
        }

        int left = Build(premise.A, shown);
        int right = Build(premise.B, shown);
        return writer.Add("and-intro", CertificateWriter.Ref(left) + " " + CertificateWriter.Ref(right), premise);
    }

    private void Pruned(Branch branch, Queue<(int Step, Formula Fact)> queue, int at, Formula disjunction)
    {
        while (disjunction.Kind == FormulaKind.Or)
        {
            if (Decide(branch, disjunction.A) == false)
            {
                int denied = ProveFloat(branch, Formula.Not(disjunction.A));
                at = writer.Add("or-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(denied), disjunction.B);
                disjunction = disjunction.B;
                continue;
            }

            if (Decide(branch, disjunction.B) == false)
            {
                int denied = ProveFloat(branch, Formula.Not(disjunction.B));
                at = writer.Add("or-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(denied), disjunction.A);
                disjunction = disjunction.A;
                continue;
            }

            if (disjunction.B.Kind == FormulaKind.Or && Decide(branch, disjunction.B.A) == false)
            {
                Formula inner = disjunction.B;
                int innerDenied = ProveFloat(branch, Formula.Not(inner.A));
                Formula shorter = Formula.Or(disjunction.A, inner.B);
                int assumed = writer.Add("assume", string.Empty, Formula.Not(shorter));
                Formula pair = Formula.And(Formula.Not(disjunction.A), Formula.Not(inner.B));
                int split = writer.Add("not-or", CertificateWriter.Ref(assumed), pair);
                int notFirst = writer.Add("and-elim", CertificateWriter.Ref(split), pair.A);
                int notLast = writer.Add("and-elim", CertificateWriter.Ref(split), pair.B);
                int innerStep = writer.Add("or-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(notFirst), inner);
                int last = writer.Add("or-elim", CertificateWriter.Ref(innerStep) + " " + CertificateWriter.Ref(innerDenied), inner.B);
                int contradiction = writer.Add("contra", CertificateWriter.Ref(last) + " " + CertificateWriter.Ref(notLast), Formula.False);
                int closed = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(Formula.Not(shorter)));
                at = writer.Add("notnot", CertificateWriter.Ref(closed), shorter);
                disjunction = shorter;
                continue;
            }

            break;
        }

        if (!branch.Seen.ContainsKey(disjunction.Text))
        {
            Emit(queue, at, disjunction);
        }
    }

    private Formula Prune(Branch branch, Formula disjunction)
    {
        while (disjunction.Kind == FormulaKind.Or)
        {
            if (Decide(branch, disjunction.A) == false)
            {
                disjunction = disjunction.B;
            }
            else if (Decide(branch, disjunction.B) == false)
            {
                disjunction = disjunction.A;
            }
            else if (disjunction.B.Kind == FormulaKind.Or && Decide(branch, disjunction.B.A) == false)
            {
                disjunction = Formula.Or(disjunction.A, disjunction.B.B);
            }
            else
            {
                break;
            }
        }

        return disjunction;
    }

    private static bool ProvableDenial(Formula conclusion) => conclusion.Kind switch
    {
        FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal => true,
        FormulaKind.Not => conclusion.A.Kind is FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal || ProvableDenial(conclusion.A),
        FormulaKind.And or FormulaKind.Or => ProvableDenial(conclusion.A) && ProvableDenial(conclusion.B),
        _ => false,
    };

    private void Tollens(Branch branch, Queue<(int Step, Formula Fact)> queue, int at, Formula implication)
    {
        List<Formula> premises = Chain(implication.A);
        var open = premises.Where(p => Decide(branch, p) is null).ToList();
        Formula remaining = open[^1];
        for (int i = open.Count - 2; i >= 0; i--)
        {
            remaining = Formula.And(open[i], remaining);
        }

        Formula wanted = Formula.Not(remaining);
        if (branch.Seen.ContainsKey(wanted.Text))
        {
            return;
        }

        var shown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Formula premise in premises)
        {
            if (!open.Contains(premise) && !shown.ContainsKey(premise.Text))
            {
                shown.Add(premise.Text, ProveFloat(branch, premise));
            }
        }

        int denied = ProveFloat(branch, Formula.Not(implication.B));
        int assumed = writer.Add("assume", string.Empty, remaining);
        var restSteps = new Dictionary<string, (int Step, Formula Fact)>(StringComparer.Ordinal) { [string.Empty] = (assumed, remaining) };
        for (int i = 0; i < open.Count; i++)
        {
            string path = new string('b', i) + (i == open.Count - 1 ? string.Empty : "a");
            shown[open[i].Text] = Reach(restSteps, path);
        }

        int premiseStep = Build(implication.A, shown);
        int concluded = writer.Add("imp-elim", CertificateWriter.Ref(at) + " " + CertificateWriter.Ref(premiseStep), implication.B);
        int contradiction = writer.Add("contra", CertificateWriter.Ref(concluded) + " " + CertificateWriter.Ref(denied), Formula.False);
        queue.Enqueue((writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), wanted), wanted));
    }

    private bool Foreign(Formula fact) =>
        Logic.TermsOf(fact).SelectMany(Logic.SubTerms).Any(t => FloatRuleFacts.IsNegation(t) && Floats?.Patterns.Contains(t) != true);

    private static Formula Joined(List<Formula> parts)
    {
        Formula joined = parts[^1];
        for (int i = parts.Count - 2; i >= 0; i--)
        {
            joined = Formula.And(parts[i], joined);
        }

        return joined;
    }

    private static List<Formula> Chain(Formula premise)
    {
        var parts = new List<Formula>();
        Formula current = premise;
        while (current.Kind == FormulaKind.And && !IsClassTest(current))
        {
            parts.Add(current.A);
            current = current.B;
        }

        parts.Add(current);
        return parts;
    }

    private static bool IsClassTest(Formula formula) =>
        formula.Kind == FormulaKind.And && formula.A.Kind == FormulaKind.AtMost && formula.B.Kind == FormulaKind.AtMost
        && formula.A.Left.IsNumber && formula.B.Right.IsNumber && formula.A.Right.Equals(formula.B.Left);

    private bool? Decide(Branch branch, Formula formula)
    {
        if (branch.Seen.ContainsKey(formula.Text))
        {
            return true;
        }

        if (branch.Seen.ContainsKey(Formula.Not(formula).Text))
        {
            return false;
        }

        switch (formula.Kind)
        {
            case FormulaKind.True:
                return true;
            case FormulaKind.False:
                return false;
            case FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal:
            {
                if (Logic.Value(formula) is bool known)
                {
                    return known;
                }

                if (Interval(formula) is bool estimated)
                {
                    return estimated;
                }

                if (!searching)
                {
                    return null;
                }

                if (formula.Kind == FormulaKind.Equal
                    ? FloatImpossible(branch, [Formula.Below(formula.Left, formula.Right)]) && FloatImpossible(branch, [Formula.Below(formula.Right, formula.Left)])
                    : FloatImpossible(branch, [Formula.Not(formula)]))
                {
                    return true;
                }

                return FloatImpossible(branch, [formula]) ? false : null;
            }

            case FormulaKind.Not:
                return Decide(branch, formula.A) is bool inner ? !inner : null;
            case FormulaKind.And:
            {
                bool? left = Decide(branch, formula.A);
                if (left == false)
                {
                    return false;
                }

                bool? right = Decide(branch, formula.B);
                if (right == false)
                {
                    return false;
                }

                if (left == true && right == true)
                {
                    return true;
                }

                return searching && Atoms(formula) is { } atoms && FloatImpossible(branch, atoms) ? false : null;
            }

            case FormulaKind.Or:
            {
                if (FiniteOf(formula) is { } finite && FiniteByClass(branch, finite))
                {
                    return true;
                }

                bool? left = Decide(branch, formula.A);
                if (left == true)
                {
                    return true;
                }

                bool? right = Decide(branch, formula.B);
                if (right == true)
                {
                    return true;
                }

                return left == false && right == false ? false : null;
            }

            case FormulaKind.Implies:
                return Decide(branch, formula.A) == true && Decide(branch, formula.B) == false ? false : null;
            default:
                return null;
        }
    }

    private (LinearForm Form, bool Equality)? FormOf(Formula literal)
    {
        if (!literalForms.TryGetValue(literal.Text, out (LinearForm Form, bool Equality)? form))
        {
            form = LinearForm.Literal(literal, boundAtoms, products);
            literalForms.Add(literal.Text, form);
        }

        return form;
    }

    private Dictionary<string, (BigInteger? Low, BigInteger? High)> Bounds(Branch branch)
    {
        var found = new Dictionary<string, (BigInteger? Low, BigInteger? High)>(StringComparer.Ordinal);
        var forms = new List<LinearForm>();
        foreach ((_, Formula fact) in branch.Literals)
        {
            if (FormOf(fact) is not { } literal)
            {
                continue;
            }

            forms.Add(literal.Form);
            if (literal.Equality)
            {
                forms.Add(literal.Form.Scaled(BigInteger.MinusOne));
            }
        }

        for (int pass = 0; pass < 4; pass++)
        {
            bool changed = false;
            foreach (LinearForm form in forms)
            {
                foreach ((string target, BigInteger factor) in form.Coefficients)
                {
                    if (BigInteger.Abs(factor) != BigInteger.One)
                    {
                        continue;
                    }

                    BigInteger rest = form.Constant;
                    bool known = true;
                    foreach ((string other, BigInteger c) in form.Coefficients)
                    {
                        if (string.Equals(other, target, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        (BigInteger? low, BigInteger? high) = found.GetValueOrDefault(other);
                        BigInteger? least = c.Sign > 0 ? low * c : high * c;
                        if (least is not { } value)
                        {
                            known = false;
                            break;
                        }

                        rest += value;
                    }

                    if (!known)
                    {
                        continue;
                    }

                    (BigInteger? lowNow, BigInteger? highNow) = found.GetValueOrDefault(target);
                    if (factor.Sign > 0 && (highNow is not { } h || -rest < h))
                    {
                        found[target] = (lowNow, -rest);
                        changed = true;
                    }
                    else if (factor.Sign < 0 && (lowNow is not { } l || rest > l))
                    {
                        found[target] = (rest, highNow);
                        changed = true;
                    }
                }
            }

            if (!changed)
            {
                break;
            }
        }

        return found;
    }

    private bool? Interval(Formula atom)
    {
        if (atom.Kind == FormulaKind.Equal)
        {
            bool? below = Interval(Formula.Below(atom.Left, atom.Right));
            bool? above = Interval(Formula.Below(atom.Right, atom.Left));
            return below == true || above == true ? false : below == false && above == false ? true : null;
        }

        if (Most(atom) is { } most && most.Sign <= 0)
        {
            return true;
        }

        return Most(Formula.Not(atom)) is { } other && other.Sign <= 0 ? false : null;
    }

    private BigInteger? Most(Formula literal)
    {
        if (FormOf(literal) is not { } found)
        {
            return null;
        }

        BigInteger total = found.Form.Constant;
        foreach ((string atom, BigInteger c) in found.Form.Coefficients)
        {
            (BigInteger? low, BigInteger? high) = bounds.GetValueOrDefault(atom);
            if ((c.Sign > 0 ? high : low) is not { } edge)
            {
                return null;
            }

            total += c * edge;
        }

        return total;
    }

    private bool FloatImpossible(Branch branch, List<Formula> atoms)
    {
        List<(int Step, Formula Fact)> linked = Linked(branch, atoms);
        string key = "float-impossible|" + string.Join("|", atoms.Select(static a => a.Text)) + "|" + string.Join(",", linked.Select(static l => l.Step.ToString(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal));
        if (impossibleCache.TryGetValue(key, out bool cached))
        {
            return cached;
        }

        if (floatChecks >= MostFloatChecks)
        {
            return false;
        }

        floatChecks++;
        var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
        bool found;
        try
        {
            found = new Elimination(scratch, products).Refute(linked.Concat(atoms.Select(static a => (0, a)))) is not null;
        }
        catch (OutOfBudget)
        {
            found = false;
        }
        finally
        {
            writer.Spend(scratch.Work);
        }

        impossibleCache[key] = found;
        return found;
    }

    private int ProveFloat(Branch branch, Formula formula)
    {
        if (branch.Seen.TryGetValue(formula.Text, out int known))
        {
            return known;
        }

        switch (formula.Kind)
        {
            case FormulaKind.True:
                return writer.Add("true", string.Empty, Formula.True);
            case FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal:
                return ShowFloat(branch, formula);
            case FormulaKind.And:
            {
                int left = ProveFloat(branch, formula.A);
                int right = ProveFloat(branch, formula.B);
                return writer.Add("and-intro", CertificateWriter.Ref(left) + " " + CertificateWriter.Ref(right), formula);
            }

            case FormulaKind.Or:
            {
                if (FiniteOf(formula) is { } finite && Decide(branch, formula.A) != true && Decide(branch, formula.B) != true)
                {
                    return ProveFinite(branch, finite);
                }

                Formula side = Decide(branch, formula.A) == true ? formula.A : formula.B;
                int shown = ProveFloat(branch, side);
                return writer.Add("or-intro", CertificateWriter.Ref(shown), formula);
            }

            case FormulaKind.Not:
                return ProveDenial(branch, formula);
            default:
                throw new OutOfBudget("the decimal facts could not be shown");
        }
    }

    private int ProveDenial(Branch branch, Formula formula)
    {
        Formula inner = formula.A;
        switch (inner.Kind)
        {
            case FormulaKind.AtMost or FormulaKind.Below or FormulaKind.Equal:
                return ShowFloat(branch, formula);
            case FormulaKind.False:
            {
                int assumed = writer.Add("assume", string.Empty, inner);
                return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(assumed), formula);
            }

            case FormulaKind.Not:
            {
                int positive = ProveFloat(branch, inner.A);
                int assumed = writer.Add("assume", string.Empty, inner);
                int contradiction = writer.Add("contra", CertificateWriter.Ref(positive) + " " + CertificateWriter.Ref(assumed), Formula.False);
                return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), formula);
            }

            case FormulaKind.Or:
            {
                int notLeft = ProveFloat(branch, Formula.Not(inner.A));
                int notRight = ProveFloat(branch, Formula.Not(inner.B));
                int assumed = writer.Add("assume", string.Empty, inner);
                int other = writer.Add("or-elim", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(notLeft), inner.B);
                int contradiction = writer.Add("contra", CertificateWriter.Ref(other) + " " + CertificateWriter.Ref(notRight), Formula.False);
                return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), formula);
            }

            case FormulaKind.Implies:
            {
                int premise = ProveFloat(branch, inner.A);
                int notConclusion = ProveFloat(branch, Formula.Not(inner.B));
                int assumed = writer.Add("assume", string.Empty, inner);
                int concluded = writer.Add("imp-elim", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(premise), inner.B);
                int contradiction = writer.Add("contra", CertificateWriter.Ref(concluded) + " " + CertificateWriter.Ref(notConclusion), Formula.False);
                return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), formula);
            }

            case FormulaKind.And:
            {
                Formula? refuted = Decide(branch, inner.A) == false ? inner.A : Decide(branch, inner.B) == false ? inner.B : null;
                if (refuted is not null)
                {
                    int denied = ProveFloat(branch, Formula.Not(refuted));
                    int assumed = writer.Add("assume", string.Empty, inner);
                    int part = writer.Add("and-elim", CertificateWriter.Ref(assumed), refuted);
                    int contradiction = writer.Add("contra", CertificateWriter.Ref(part) + " " + CertificateWriter.Ref(denied), Formula.False);
                    return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), formula);
                }

                int opened = writer.Add("assume", string.Empty, inner);
                var steps = new List<(int Step, Formula Fact)>();
                Split(opened, inner, steps);
                int found = new Elimination(writer, products).Refute(Linked(branch, steps.Select(static s => s.Fact)).Concat(steps))
                    ?? throw new OutOfBudget("the whole-number search could not repeat a contradiction it had found");
                return writer.Add("close", CertificateWriter.Ref(opened) + " " + CertificateWriter.Ref(found), formula);
            }

            default:
                throw new OutOfBudget("the decimal facts could not be shown");
        }
    }

    private void Emit(Queue<(int Step, Formula Fact)> queue, int step, Formula fact)
    {
        if (fact.Kind == FormulaKind.And)
        {
            Emit(queue, writer.Add("and-elim", CertificateWriter.Ref(step), fact.A), fact.A);
            Emit(queue, writer.Add("and-elim", CertificateWriter.Ref(step), fact.B), fact.B);
            return;
        }

        if (FiniteOf(fact) is not { } v)
        {
            queue.Enqueue((step, fact));
            return;
        }

        Formula range = FloatRuleFacts.InRange(v);
        queue.Enqueue((ByCases(step, fact, range.A), range.A));
        queue.Enqueue((ByCases(step, fact, range.B), range.B));
        Formula nan = FloatRuleFacts.NaN(v);
        int notLow = Disjoint(step, fact, nan.A);
        int notHigh = Disjoint(step, fact, nan.B);
        int assumed = writer.Add("assume", string.Empty, nan);
        int other = writer.Add("or-elim", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(notLow), nan.B);
        int contradiction = writer.Add("contra", CertificateWriter.Ref(other) + " " + CertificateWriter.Ref(notHigh), Formula.False);
        Formula notNaN = Formula.Not(nan);
        queue.Enqueue((writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), notNaN), notNaN));
        Formula positive = Formula.Equal(v, Term.Number(FloatRuleFacts.PositiveInfinity));
        Formula negative = Formula.Equal(v, Term.Number(FloatRuleFacts.NegativeInfinity));
        queue.Enqueue((Disjoint(step, fact, positive), Formula.Not(positive)));
        queue.Enqueue((Disjoint(step, fact, negative), Formula.Not(negative)));
    }

    private int Disjoint(int finiteStep, Formula finite, Formula target)
    {
        int assumed = writer.Add("assume", string.Empty, target);
        var targetSteps = new List<(int Step, Formula Fact)>();
        Split(assumed, target, targetSteps);
        int first = writer.Add("assume", string.Empty, finite.A);
        var firstSteps = new List<(int Step, Formula Fact)>();
        Split(first, finite.A, firstSteps);
        int firstFalse = new Elimination(writer, products).Refute(targetSteps.Concat(firstSteps))
            ?? throw new OutOfBudget("a finite decimal pattern could not be told apart from another class");
        int notFirst = writer.Add("close", CertificateWriter.Ref(first) + " " + CertificateWriter.Ref(firstFalse), Formula.Not(finite.A));
        int second = writer.Add("or-elim", CertificateWriter.Ref(finiteStep) + " " + CertificateWriter.Ref(notFirst), finite.B);
        var secondSteps = new List<(int Step, Formula Fact)>();
        Split(second, finite.B, secondSteps);
        int secondFalse = new Elimination(writer, products).Refute(targetSteps.Concat(secondSteps))
            ?? throw new OutOfBudget("a finite decimal pattern could not be told apart from another class");
        return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(secondFalse), Formula.Not(target));
    }

    private int ByCases(int finiteStep, Formula finite, Formula goal)
    {
        Formula denied = Formula.Not(goal);
        int closed = Disjoint(finiteStep, finite, denied);
        return writer.Add("notnot", CertificateWriter.Ref(closed), goal);
    }

    private static Term? FiniteOf(Formula formula)
    {
        if (formula.Kind != FormulaKind.Or || formula.A.Kind != FormulaKind.And || formula.A.A.Kind != FormulaKind.AtMost)
        {
            return null;
        }

        Term v = formula.A.A.Right;
        return formula.Equals(FloatRuleFacts.Fin(v)) ? v : null;
    }

    private bool FiniteByClass(Branch branch, Term v) =>
        branch.Seen.ContainsKey(Formula.Not(FloatRuleFacts.NaN(v)).Text)
        && Decide(branch, FloatRuleFacts.InRange(v)) == true
        && Decide(branch, Formula.Equal(v, Term.Number(FloatRuleFacts.PositiveInfinity))) == false
        && Decide(branch, Formula.Equal(v, Term.Number(FloatRuleFacts.NegativeInfinity))) == false;

    private int ProveFinite(Branch branch, Term v)
    {
        Formula kind = FloatRuleFacts.Kind(v);
        int range = ProveFloat(branch, kind.A);
        int rule = writer.Add("fkind", v.Text, kind);
        int facts = writer.Add("imp-elim", CertificateWriter.Ref(rule) + " " + CertificateWriter.Ref(range), kind.B);
        Formula classes = kind.B.A;
        int all = writer.Add("and-elim", CertificateWriter.Ref(facts), classes);
        int notNaN = ProveFloat(branch, Formula.Not(classes.A));
        int rest = writer.Add("or-elim", CertificateWriter.Ref(all) + " " + CertificateWriter.Ref(notNaN), classes.B);
        int notInfinite = ProveFloat(branch, Formula.Not(classes.B.B));
        return writer.Add("or-elim", CertificateWriter.Ref(rest) + " " + CertificateWriter.Ref(notInfinite), classes.B.A);
    }

    private int ShowFloat(Branch branch, Formula fact)
    {
        if (fact.Kind == FormulaKind.Equal)
        {
            int below = ShowFloat(branch, Formula.Not(Formula.Below(fact.Left, fact.Right)));
            int above = ShowFloat(branch, Formula.Not(Formula.Below(fact.Right, fact.Left)));
            Formula equal = fact;
            int denied = writer.Add("assume", string.Empty, Formula.Not(equal));
            Formula split = Formula.Or(Formula.Below(fact.Left, fact.Right), Formula.Below(fact.Right, fact.Left));
            int either = writer.Add("neq", CertificateWriter.Ref(denied), split);
            int other = writer.Add("or-elim", CertificateWriter.Ref(either) + " " + CertificateWriter.Ref(below), split.B);
            int contradiction = writer.Add("contra", CertificateWriter.Ref(other) + " " + CertificateWriter.Ref(above), Formula.False);
            int closed = writer.Add("close", CertificateWriter.Ref(denied) + " " + CertificateWriter.Ref(contradiction), Formula.Not(Formula.Not(equal)));
            return writer.Add("notnot", CertificateWriter.Ref(closed), equal);
        }

        if (fact.Kind == FormulaKind.Not && fact.A.Kind == FormulaKind.Not)
        {
            return ProveFloat(branch, fact);
        }

        Formula denial = fact.Kind == FormulaKind.Not ? fact.A : Formula.Not(fact);
        int assumed = writer.Add("assume", string.Empty, denial);
        int found = new Elimination(writer, products).Refute(Linked(branch, [denial]).Append((assumed, denial)))
            ?? throw new OutOfBudget("the whole-number search could not repeat a contradiction it had found");
        int shut = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(found), Formula.Not(denial));
        return fact.Kind == FormulaKind.Not ? shut : writer.Add("notnot", CertificateWriter.Ref(shut), fact);
    }

    private List<(int Step, Formula Fact)> Linked(Branch branch, IEnumerable<Formula> start)
    {
        var atoms = new HashSet<string>(start.SelectMany(LinearAtoms), StringComparer.Ordinal);
        var chosen = new List<(int Step, Formula Fact)>();
        var waiting = new List<((int Step, Formula Fact) Literal, HashSet<string> Atoms)>();
        foreach ((int Step, Formula Fact) literal in branch.Literals)
        {
            if (!literalAtoms.TryGetValue(literal.Fact.Text, out string[]? ownAtoms))
            {
                ownAtoms = [.. LinearAtoms(literal.Fact).Distinct(StringComparer.Ordinal)];
                literalAtoms.Add(literal.Fact.Text, ownAtoms);
            }

            var own = new HashSet<string>(ownAtoms, StringComparer.Ordinal);
            if (own.Count == 0)
            {
                chosen.Add(literal);
            }
            else
            {
                waiting.Add((literal, own));
            }
        }

        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                if (waiting[i].Atoms.Overlaps(atoms))
                {
                    chosen.Add(waiting[i].Literal);
                    atoms.UnionWith(waiting[i].Atoms);
                    waiting.RemoveAt(i);
                    grew = true;
                }
            }
        }

        return chosen;
    }

    private static IEnumerable<string> LinearAtoms(Formula formula)
    {
        var found = new List<string>();
        foreach (Term term in Logic.TermsOf(formula))
        {
            CollectAtoms(term, found);
        }

        return found;
    }

    private static void CollectAtoms(Term term, List<string> found)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                return;
            case TermKind.Add or TermKind.Subtract:
                CollectAtoms(term.Args[0], found);
                CollectAtoms(term.Args[1], found);
                return;
            case TermKind.Multiply when term.Args[0].IsNumber || term.Args[1].IsNumber:
                CollectAtoms(term.Args[0], found);
                CollectAtoms(term.Args[1], found);
                return;
            case TermKind.Multiply:
                found.Add(term.Text);
                CollectAtoms(term.Args[0], found);
                CollectAtoms(term.Args[1], found);
                return;
            default:
                found.Add(term.Text);
                return;
        }
    }

    private static Dictionary<string, BigInteger> ConstantValues(Formula fact)
    {
        var found = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        foreach (Term term in Logic.TermsOf(fact).SelectMany(Logic.SubTerms))
        {
            if (FloatRuleFacts.IsValue(term) && term.Args[0].IsNumber && !found.ContainsKey(term.Text)
                && term.Args[0].Value >= FloatRuleFacts.Min64 && term.Args[0].Value <= FloatRuleFacts.Max64)
            {
                found.Add(term.Text, FloatRuleFacts.Units((long)term.Args[0].Value));
            }
        }

        return found;
    }

    private static Formula Replace(Formula formula, IReadOnlyDictionary<string, BigInteger> constants) => formula.Kind switch
    {
        FormulaKind.True or FormulaKind.False or FormulaKind.Name => formula,
        FormulaKind.Not => Formula.Not(Replace(formula.A, constants)),
        FormulaKind.And => Formula.And(Replace(formula.A, constants), Replace(formula.B, constants)),
        FormulaKind.Or => Formula.Or(Replace(formula.A, constants), Replace(formula.B, constants)),
        FormulaKind.Implies => Formula.Implies(Replace(formula.A, constants), Replace(formula.B, constants)),
        FormulaKind.Equal => Formula.Equal(Replace(formula.Left, constants), Replace(formula.Right, constants)),
        FormulaKind.AtMost => Formula.AtMost(Replace(formula.Left, constants), Replace(formula.Right, constants)),
        FormulaKind.Below => Formula.Below(Replace(formula.Left, constants), Replace(formula.Right, constants)),
        _ => formula,
    };

    private static Term Replace(Term term, IReadOnlyDictionary<string, BigInteger> constants)
    {
        if (constants.TryGetValue(term.Text, out BigInteger value))
        {
            return Term.Number(value);
        }

        if (term.Args.Count == 0)
        {
            return term;
        }

        Term[] args = [.. term.Args.Select(a => Replace(a, constants))];
        return term.Kind == TermKind.Apply ? Term.Apply(term.Head, args) : Term.Exact(term.Kind, args[0], args[1]);
    }
}
