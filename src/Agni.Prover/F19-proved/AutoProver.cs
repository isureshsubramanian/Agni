using System.Globalization;
using System.Numerics;
using Agni.Kernel;

namespace Agni.Prover;

public sealed record ProofAttempt(string? Certificate, string Reason, int Steps)
{
    public long Work { get; init; }

    public IReadOnlyList<IReadOnlyList<Formula>> Open { get; init; } = [];

    public string? SolverReason { get; init; }

    public long SolverWork { get; init; }

    public int Searches { get; init; }

    public bool Found => Certificate is not null;
}

public static class AutoProver
{
    public const int DefaultStepBudget = 100_000;

    public const long DefaultWorkBudget = 2_000_000;

    public const int MaxRetryAssumptions = 400;

    public const string KernelRefusedStart = "the kernel refused the prover's certificate at step ";

    public static string KernelRefused(KernelResult verdict)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        return KernelRefusedStart + verdict.Step.ToString(CultureInfo.InvariantCulture) + ": " + verdict.Reason;
    }

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions) =>
        Prove(goal, assumptions, DefaultStepBudget, DefaultWorkBudget);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int orderSeed) =>
        Prove(goal, assumptions, DefaultStepBudget, DefaultWorkBudget, null, orderSeed, CancellationToken.None);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int stepBudget, long workBudget) =>
        Prove(goal, assumptions, stepBudget, workBudget, CancellationToken.None);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int stepBudget, long workBudget, CancellationToken cancellationToken) =>
        Prove(goal, assumptions, stepBudget, workBudget, null, 0, cancellationToken);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int stepBudget, long workBudget, int orderSeed, CancellationToken cancellationToken) =>
        Prove(goal, assumptions, stepBudget, workBudget, null, orderSeed, cancellationToken);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int stepBudget, long workBudget, SolverAccount? solver, CancellationToken cancellationToken) =>
        Prove(goal, assumptions, stepBudget, workBudget, solver, 0, cancellationToken);

    public static ProofAttempt Prove(Formula goal, IReadOnlyList<Formula> assumptions, int stepBudget, long workBudget, SolverAccount? solver, int orderSeed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(assumptions);
        solver?.BeginGoal();
        List<int> relevant = ProofOrder.Permute(Relevant(goal, assumptions), orderSeed);
        ProofAttempt first = Attempt(goal, assumptions, relevant, stepBudget, workBudget, solver, orderSeed, cancellationToken);
        if (first.Found || relevant.Count == assumptions.Count || assumptions.Count > MaxRetryAssumptions)
        {
            return first;
        }

        List<int> all = ProofOrder.Indices(assumptions.Count, orderSeed);
        ProofAttempt second = Attempt(goal, assumptions, all, stepBudget, workBudget, solver, orderSeed, cancellationToken);
        string reason = !second.Found && first.Reason.StartsWith(KernelRefusedStart, StringComparison.Ordinal) ? first.Reason : second.Reason;
        return second with { Reason = reason, Work = first.Work + second.Work, SolverWork = first.SolverWork + second.SolverWork, Searches = first.Searches + second.Searches, SolverReason = second.SolverReason ?? first.SolverReason };
    }

    private static ProofAttempt Attempt(Formula goal, IReadOnlyList<Formula> assumptions, List<int> chosen, int stepBudget, long workBudget, SolverAccount? solver, int orderSeed, CancellationToken cancellationToken)
    {
        var writer = new CertificateWriter(stepBudget, workBudget, cancellationToken);
        var refuter = new Refuter(writer, Taken(goal, assumptions)) { Algebra = solver?.AlgebraLimits, Account = solver };
        try
        {
            var start = new List<(int Step, Formula Fact)>();
            Formula negated = Formula.Not(goal);
            start.Add((writer.Add("goal", string.Empty, negated), negated));
            foreach (int index in chosen)
            {
                start.Add((writer.Add("hyp", (index + 1).ToString(CultureInfo.InvariantCulture), assumptions[index]), assumptions[index]));
            }

            IReadOnlyList<Formula> divisionSource = orderSeed == 0
                ? assumptions
                : [.. ProofOrder.Indices(assumptions.Count, orderSeed).Select(i => assumptions[i])];
            foreach ((Term dividend, BigInteger divisor) in Divisions(goal, divisionSource))
            {
                Formula fact = DivisionFact(dividend, divisor);
                start.Add((writer.Add("div", dividend.Text + " " + divisor.ToString(CultureInfo.InvariantCulture), fact), fact));
            }

            refuter.Target = (start[0].Step, goal);
            refuter.Floats = FloatOrigin.Of(chosen.Select(index => assumptions[index]).Prepend(goal));
            int? contradiction = refuter.Refute(new Branch(), start);
            if (contradiction is not int found)
            {
                return new ProofAttempt(null, "the prover found a case it could not rule out", writer.Steps)
                { Work = writer.Work, Open = refuter.Open, SolverReason = refuter.SearchReason, SolverWork = refuter.AlgebraSteps, Searches = refuter.Searches };
            }

            writer.Conclude(found);
            string certificate = writer.Trimmed();
            if (CertificateWriter.HasQuotientBounds(certificate))
            {
                KernelResult verdict = CertificateWriter.Check(goal, assumptions, certificate, Math.Min(stepBudget, ProofKernel.MaxStepBudget));
                if (!verdict.IsAccepted)
                {
                    return new ProofAttempt(null, KernelRefused(verdict), writer.Steps) { Work = writer.Work, SolverWork = refuter.AlgebraSteps, Searches = refuter.Searches };
                }
            }

            return new ProofAttempt(certificate, "proved", writer.Steps) { Work = writer.Work, SolverWork = refuter.AlgebraSteps, Searches = refuter.Searches };
        }
        catch (OutOfBudget budget)
        {
            return new ProofAttempt(null, budget.Message, writer.Steps) { Work = writer.Work, SolverReason = refuter.SearchReason, SolverWork = refuter.AlgebraSteps, Searches = refuter.Searches };
        }
    }

    public static Formula DivisionFact(Term dividend, BigInteger divisor)
    {
        ArgumentNullException.ThrowIfNull(dividend);
        Term k = Term.Number(divisor);
        Term zero = Term.Number(BigInteger.Zero);
        Term quotient = Term.Exact(TermKind.Divide, dividend, k);
        Term remainder = Term.Exact(TermKind.Remainder, dividend, k);
        Term sum = Term.Exact(TermKind.Add, Term.Exact(TermKind.Multiply, k, quotient), remainder);
        Formula below = Formula.Below(remainder, Term.Number(BigInteger.Abs(divisor)));
        Formula above = Formula.Below(Term.Number(-BigInteger.Abs(divisor)), remainder);
        Formula positive = Formula.Implies(Formula.AtMost(zero, dividend), Formula.AtMost(zero, remainder));
        Formula negative = Formula.Implies(Formula.AtMost(dividend, zero), Formula.AtMost(remainder, zero));
        return Formula.And(
            Formula.Equal(dividend, sum),
            Formula.And(below, Formula.And(above, Formula.And(positive, negative))));
    }

    internal static HashSet<string> Taken(Formula goal, IReadOnlyList<Formula> assumptions)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (Formula formula in assumptions.Prepend(goal))
        {
            AddNames(formula, taken);
        }

        return taken;
    }

    private static void AddNames(Formula formula, HashSet<string> taken)
    {
        if (formula.Kind == FormulaKind.Name || formula.IsQuantifier)
        {
            taken.Add(formula.Head);
        }

        foreach (Term term in formula.Terms.SelectMany(Logic.SubTerms))
        {
            if (term.Kind is TermKind.Name or TermKind.Apply)
            {
                taken.Add(term.Head);
            }
        }

        foreach (Formula part in formula.Parts)
        {
            AddNames(part, taken);
        }
    }

    private static List<int> Relevant(Formula goal, IReadOnlyList<Formula> assumptions)
    {
        var names = new HashSet<string>(Logic.NamesOf(goal), StringComparer.Ordinal);
        var chosen = new SortedSet<int>();
        var namesOf = assumptions.Select(a => new HashSet<string>(Logic.NamesOf(a), StringComparer.Ordinal)).ToList();
        for (int i = 0; i < assumptions.Count; i++)
        {
            if (namesOf[i].Count == 0)
            {
                chosen.Add(i);
            }
        }

        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = 0; i < assumptions.Count; i++)
            {
                if (!chosen.Contains(i) && namesOf[i].Overlaps(names))
                {
                    chosen.Add(i);
                    names.UnionWith(namesOf[i]);
                    grew = true;
                }
            }
        }

        return [.. chosen];
    }

    internal static List<(Term Dividend, BigInteger Divisor)> Divisions(Formula goal, IReadOnlyList<Formula> assumptions)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<(Term, BigInteger)>();
        foreach (Formula formula in assumptions.Prepend(goal))
        {
            foreach (Term term in Logic.TermsOf(formula))
            {
                if (term.Kind is TermKind.Divide or TermKind.Remainder
                    && term.Args[1].IsNumber
                    && !term.Args[1].Value.IsZero
                    && seen.Add(term.Args[0].Text + "/" + term.Args[1].Text))
                {
                    found.Add((term.Args[0], term.Args[1].Value));
                }
            }
        }

        return found;
    }
}

internal sealed class Branch
{
    public Branch()
    {
    }

    private Branch(Branch other)
    {
        Seen = new Dictionary<string, int>(other.Seen, StringComparer.Ordinal);
        Literals = [.. other.Literals];
        Choices = [.. other.Choices];
        Universals = [.. other.Universals];
        Instances = new HashSet<string>(other.Instances, StringComparer.Ordinal);
        Ground = new Dictionary<string, Term>(other.Ground, StringComparer.Ordinal);
        Bounded = new Dictionary<string, (BigInteger Least, BigInteger Most)>(other.Bounded, StringComparer.Ordinal);
        BoundedQuotients = new HashSet<string>(other.BoundedQuotients, StringComparer.Ordinal);
        Rounds = other.Rounds;
        TextRequests = new HashSet<string>(other.TextRequests, StringComparer.Ordinal);
        TextShifted = new HashSet<string>(other.TextShifted, StringComparer.Ordinal);
        TextInstances = other.TextInstances;
        TextSame = other.TextSame;
        TextLater = [.. other.TextLater];
    }

    public List<(int Step, Formula Equal)> TextLater { get; } = [];

    public int TextSame { get; set; }

    public HashSet<string> TextRequests { get; } = new(StringComparer.Ordinal);

    public HashSet<string> TextShifted { get; } = new(StringComparer.Ordinal);

    public int TextInstances { get; set; }

    public List<(int Step, Formula Fact)> Universals { get; } = [];

    public HashSet<string> Instances { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Term> Ground { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Tried { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Checked { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, (BigInteger Least, BigInteger Most)> Bounded { get; } = new(StringComparer.Ordinal);

    public HashSet<string> BoundedQuotients { get; } = new(StringComparer.Ordinal);

    public int Rounds { get; set; }

    public void AddGround(Formula fact)
    {
        foreach (Term term in Substitution.Ground(fact))
        {
            Ground.TryAdd(term.Text, term);
        }
    }

    public Dictionary<string, int> Seen { get; } = new(StringComparer.Ordinal);

    public List<(int Step, Formula Fact)> Literals { get; } = [];

    public List<(int Step, Formula Fact)> Choices { get; } = [];

    public Branch Copy() => new(this);
}

internal sealed partial class Refuter
{
    private readonly CertificateWriter writer;

    private readonly HashSet<string> taken;

    private int witnesses;

    public Refuter(CertificateWriter writer, HashSet<string> taken)
    {
        this.writer = writer;
        this.taken = taken;
    }

    public const int MostOpenCases = 8;

    private readonly List<IReadOnlyList<Formula>> open = [];

    private bool spent;

    public IReadOnlyList<IReadOnlyList<Formula>> Open => [.. open, .. pinned];

    public int? Refute(Branch branch, IEnumerable<(int Step, Formula Fact)> start)
    {
        var queue = new Queue<(int Step, Formula Fact)>(start);
        while (true)
        {
            while (queue.Count > 0)
            {
                (int step, Formula fact) = queue.Dequeue();
                if (Take(branch, queue, step, fact) is int found)
                {
                    return found;
                }
            }

            if (new Elimination(writer, products).Refute(branch.Literals) is int arithmetic)
            {
                return arithmetic;
            }

            if (BoundProducts(branch, queue) || Propagate(branch, queue) || TextFacts(branch, queue) || Instantiate(branch, queue)
                || Congruence(branch, queue) || BoundQuotients(branch, queue))
            {
                continue;
            }

            if (!Split(branch, queue, out int? closed))
            {
                return null;
            }

            if (closed is int done)
            {
                return done;
            }
        }
    }

    private int? Take(Branch branch, Queue<(int Step, Formula Fact)> queue, int step, Formula fact)
    {
        writer.Spend(1);
        if (fact.Kind == FormulaKind.False)
        {
            return step;
        }

        if (branch.Seen.ContainsKey(fact.Text))
        {
            return null;
        }

        if (fact.Kind == FormulaKind.Not && branch.Seen.TryGetValue(fact.A.Text, out int positive))
        {
            return writer.Add("contra", Refs(positive, step), Formula.False);
        }

        if (branch.Seen.TryGetValue(Formula.Not(fact).Text, out int negative))
        {
            return writer.Add("contra", Refs(step, negative), Formula.False);
        }

        branch.Seen.Add(fact.Text, step);
        switch (fact.Kind)
        {
            case FormulaKind.True:
                break;
            case FormulaKind.And:
                Push(queue, "and-elim", step, fact.A);
                Push(queue, "and-elim", step, fact.B);
                break;
            case FormulaKind.Or:
                branch.Choices.Add((step, fact));
                branch.AddGround(fact);
                break;
            case FormulaKind.Forall:
                branch.Universals.Add((step, fact));
                branch.AddGround(fact);
                break;
            case FormulaKind.Exists:
                Witness(queue, step, fact);
                break;
            case FormulaKind.Implies:
                Push(queue, "imp-or", step, Formula.Or(Formula.Not(fact.A), fact.B));
                break;
            case FormulaKind.Not:
                return Negated(branch, queue, step, fact);
            default:
                branch.Literals.Add((step, fact));
                branch.AddGround(fact);
                break;
        }

        return null;
    }

    private int? Negated(Branch branch, Queue<(int Step, Formula Fact)> queue, int step, Formula fact)
    {
        Formula inner = fact.A;
        switch (inner.Kind)
        {
            case FormulaKind.True:
                int truth = writer.Add("true", string.Empty, Formula.True);
                return writer.Add("contra", Refs(truth, step), Formula.False);
            case FormulaKind.False:
                break;
            case FormulaKind.Not:
                Push(queue, "notnot", step, inner.A);
                break;
            case FormulaKind.And:
                Push(queue, "not-and", step, Formula.Or(Formula.Not(inner.A), Formula.Not(inner.B)));
                break;
            case FormulaKind.Or:
                Push(queue, "not-or", step, Formula.And(Formula.Not(inner.A), Formula.Not(inner.B)));
                break;
            case FormulaKind.Implies:
                Push(queue, "not-imp", step, Formula.And(inner.A, Formula.Not(inner.B)));
                break;
            case FormulaKind.Equal:
                if (TextEquality(branch, queue, inner))
                {
                    branch.TextLater.Add((step, inner));
                    break;
                }

                Push(queue, "neq", step, Formula.Or(Formula.Below(inner.Left, inner.Right), Formula.Below(inner.Right, inner.Left)));
                break;
            case FormulaKind.Forall:
                Push(queue, "not-forall", step, Formula.Exists(inner.Head, Formula.Not(inner.A)));
                break;
            case FormulaKind.Exists:
                Push(queue, "not-exists", step, Formula.Forall(inner.Head, Formula.Not(inner.A)));
                break;
            default:
                branch.Literals.Add((step, fact));
                branch.AddGround(fact);
                break;
        }

        return null;
    }

    private bool Split(Branch branch, Queue<(int Step, Formula Fact)> queue, out int? closed)
    {
        closed = null;
        for (int i = 0; i < branch.Choices.Count; i++)
        {
            (int step, Formula choice) = branch.Choices[i];
            if (branch.Seen.ContainsKey(choice.A.Text) || branch.Seen.ContainsKey(choice.B.Text))
            {
                branch.Choices.RemoveAt(i);
                i--;
                continue;
            }

            if (branch.Seen.TryGetValue(Formula.Not(choice.A).Text, out int notA))
            {
                branch.Choices.RemoveAt(i);
                Push(queue, "or-elim", step, notA, choice.B);
                return true;
            }

            if (branch.Seen.TryGetValue(Formula.Not(choice.B).Text, out int notB))
            {
                branch.Choices.RemoveAt(i);
                Push(queue, "or-elim", step, notB, choice.A);
                return true;
            }
        }

        if (branch.Choices.Count == 0)
        {
            if (FloatFacts(branch, queue, definite: false))
            {
                return true;
            }

            if ((NonLinear(branch) ?? RefuteInteger(branch) ?? Residues(branch) ?? LevelTwo(branch) ?? Branching(branch)) is int proved)
            {
                closed = proved;
                return true;
            }

            AddOpen(branch);
            return false;
        }

        (int orStep, Formula or) = branch.Choices[0];
        branch.Choices.RemoveAt(0);
        int assumed = writer.Add("assume", string.Empty, or.A);
        int? inside = Refute(branch.Copy(), [(assumed, or.A)]);
        if (inside is not int contradiction)
        {
            Explore(branch, or.B);
            return false;
        }

        Formula denied = Formula.Not(or.A);
        int close = writer.Add("close", Refs(assumed, contradiction), denied);
        queue.Enqueue((close, denied));
        Push(queue, "or-elim", orStep, close, or.B);
        return true;
    }

    private void Explore(Branch branch, Formula other)
    {
        if (spent || open.Count == 0 || open.Count >= MostOpenCases)
        {
            return;
        }

        try
        {
            int assumed = writer.Add("assume", string.Empty, other);
            Refute(branch.Copy(), [(assumed, other)]);
        }
        catch (OutOfBudget)
        {
            spent = true;
        }
    }

    private void Push(Queue<(int Step, Formula Fact)> queue, string rule, int from, Formula result) =>
        queue.Enqueue((writer.Add(rule, CertificateWriter.Ref(from), result), result));

    private void Push(Queue<(int Step, Formula Fact)> queue, string rule, int first, int second, Formula result) =>
        queue.Enqueue((writer.Add(rule, Refs(first, second), result), result));

    private static string Refs(int first, int second) => CertificateWriter.Ref(first) + " " + CertificateWriter.Ref(second);
}
