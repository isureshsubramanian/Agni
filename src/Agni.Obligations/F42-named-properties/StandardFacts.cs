using System.Numerics;
using Agni.Kernel;
using Agni.Prover;

namespace Agni.Obligations;

public sealed record StandardStep(string Name, Formula Goal, IReadOnlyList<Formula> Assumptions)
{
    public IReadOnlyList<DefinitionUse> Uses { get; init; } = [];
}

public sealed record DefinitionUse(Formula Definition, IReadOnlyList<Term> Values, Formula Instance);

public sealed record StandardFact(string Name, string Reading, Formula Statement, IReadOnlyList<StandardStep> Steps);

public sealed record StandardStepResult(string Fact, string Step, bool Accepted, string Reason);

public static class StandardFacts
{
    private static Term N(string name) => Term.Name(name);

    private static Term Int(long value) => Term.Number(new BigInteger(value));

    private static Term At(Term list, Term index) => Term.Apply(Walker.ItemName, [list, index]);

    private static Term Occ(Term list, Term start, Term end, Term value) => PropertyFacts.Count(list, start, end, value);

    private static Term One(Term item, Term value) => PropertyFacts.Indicator(item, value);

    private static Term Plus(Term a, Term b) => Term.Exact(TermKind.Add, a, b);

    public static Formula EmptyRule()
    {
        Term l = N("dl");
        Term a = N("da");
        Term b = N("db");
        Term v = N("dv");
        return Formula.Forall("dl", Formula.Forall("da", Formula.Forall("db", Formula.Forall("dv",
            Formula.Implies(Formula.AtMost(b, a), Formula.Equal(Occ(l, a, b, v), Int(0)))))));
    }

    public static Formula StepRule()
    {
        Term l = N("dl");
        Term a = N("da");
        Term b = N("db");
        Term c = N("dc");
        Term v = N("dv");
        return Formula.Forall("dl", Formula.Forall("da", Formula.Forall("db", Formula.Forall("dc", Formula.Forall("dv",
            Formula.Implies(
                Formula.And(Formula.AtMost(a, b), Formula.Equal(c, Plus(b, Int(1)))),
                Formula.Equal(Occ(l, a, c, v), Plus(Occ(l, a, b, v), One(At(l, b), v)))))))));
    }

    public static Formula OneRule()
    {
        Term t = N("dt");
        Term v = N("dv");
        return Formula.Forall("dt", Formula.Forall("dv", Formula.Or(
            Formula.And(Formula.Equal(t, v), Formula.Equal(One(t, v), Int(1))),
            Formula.And(Formula.Not(Formula.Equal(t, v)), Formula.Equal(One(t, v), Int(0))))));
    }

    public static IReadOnlyList<Formula> Definitions() => [EmptyRule(), StepRule(), OneRule()];

    public static DefinitionUse Use(Formula definition, IReadOnlyList<Term> values)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(values);
        Formula current = definition;
        foreach (Term value in values)
        {
            current = Substitution.Replace(current.A, current.Head, value);
        }

        return new DefinitionUse(definition, values, current);
    }

    public static IReadOnlyList<StandardFact> All { get; } = [Shifted(), AfterPush(), AfterSet()];

    private static Formula Agree(Term made, Term source, Term start, Term upTo, Term? changed)
    {
        Term k = N("k");
        Formula inside = Formula.And(Formula.AtMost(Int(0), k), Formula.Below(k, upTo));
        if (changed is not null)
        {
            inside = Formula.And(inside, Formula.Not(Formula.Equal(k, changed)));
        }

        return Formula.Forall("k", Formula.Implies(inside, Formula.Equal(At(made, k), At(source, Plus(start, k)))));
    }

    private static StandardStep Step(string name, Formula goal, IEnumerable<Formula> given, IEnumerable<DefinitionUse> uses)
    {
        List<DefinitionUse> used = [.. uses];
        return new StandardStep(name, goal, [.. used.Select(static u => u.Instance), .. given]) { Uses = used };
    }

    private static StandardFact Shifted()
    {
        Term m = N("M");
        Term l = N("L");
        Term s = N("s");
        Term n = N("n");
        Term i = N("i");
        Term v = N("v");
        Term next = Plus(i, Int(1));
        Formula agree = Agree(m, l, s, n, null);
        Formula Holds(Term upTo) => Formula.Equal(Occ(m, Int(0), upTo, v), Occ(l, s, Plus(s, upTo), v));
        StandardStep start = Step(
            "start",
            Holds(Int(0)),
            [Formula.AtMost(Int(0), n), agree],
            [Use(EmptyRule(), [m, Int(0), Int(0), v]), Use(EmptyRule(), [l, s, Plus(s, Int(0)), v])]);
        StandardStep step = Step(
            "step",
            Holds(next),
            [Formula.AtMost(Int(0), n), agree, Formula.AtMost(Int(0), i), Formula.Below(i, n), Holds(i)],
            [
                Use(StepRule(), [m, Int(0), i, next, v]),
                Use(StepRule(), [l, s, Plus(s, i), Plus(s, next), v]),
                Use(OneRule(), [At(m, i), v]),
                Use(OneRule(), [At(l, Plus(s, i)), v]),
            ]);
        return new StandardFact(
            "same counts on matching items",
            "if two stretches of n items match item by item, every value is counted the same number of times in both",
            Formula.Implies(Formula.And(Formula.AtMost(Int(0), n), agree), Holds(n)),
            [start, step]);
    }

    private static StandardFact AfterPush()
    {
        Term m = N("M");
        Term l = N("L");
        Term s = N("s");
        Term n = N("n");
        Term x = N("x");
        Term v = N("v");
        Formula shifted = Formula.Equal(Occ(m, Int(0), n, v), Occ(l, s, Plus(s, n), v));
        Formula[] given = [Formula.AtMost(Int(0), n), Formula.Equal(At(m, n), x), shifted];
        Formula goal = Formula.Equal(Occ(m, Int(0), Plus(n, Int(1)), v), Plus(Occ(l, s, Plus(s, n), v), One(x, v)));
        return new StandardFact(
            "push adds one",
            "after push(x), x is counted once more and every other value the same",
            Formula.Implies(Formula.AllOf(given), goal),
            [Step("whole", goal, given, [Use(StepRule(), [m, Int(0), n, Plus(n, Int(1)), v]), Use(OneRule(), [At(m, n), v]), Use(OneRule(), [x, v])])]);
    }

    private static StandardFact AfterSet()
    {
        Term m = N("M");
        Term l = N("L");
        Term s = N("s");
        Term n = N("n");
        Term p = N("p");
        Term x = N("x");
        Term i = N("i");
        Term v = N("v");
        Term next = Plus(i, Int(1));
        Term old = At(l, Plus(s, p));
        Formula Holds(Term upTo) => Formula.And(
            Formula.Implies(Formula.AtMost(upTo, p), Formula.Equal(Occ(m, Int(0), upTo, v), Occ(l, s, Plus(s, upTo), v))),
            Formula.Implies(Formula.Below(p, upTo), Formula.Equal(Plus(Occ(m, Int(0), upTo, v), One(old, v)), Plus(Occ(l, s, Plus(s, upTo), v), One(x, v)))));
        Formula[] given =
        [
            Formula.AtMost(Int(0), p),
            Formula.Below(p, n),
            Formula.Equal(At(m, p), x),
            Agree(m, l, s, n, p),
        ];
        StandardStep start = Step(
            "start",
            Holds(Int(0)),
            given,
            [Use(EmptyRule(), [m, Int(0), Int(0), v]), Use(EmptyRule(), [l, s, Plus(s, Int(0)), v])]);
        StandardStep step = Step(
            "step",
            Holds(next),
            [.. given, Formula.AtMost(Int(0), i), Formula.Below(i, n), Holds(i)],
            [
                Use(StepRule(), [m, Int(0), i, next, v]),
                Use(StepRule(), [l, s, Plus(s, i), Plus(s, next), v]),
                Use(OneRule(), [At(m, i), v]),
                Use(OneRule(), [At(l, Plus(s, i)), v]),
                Use(OneRule(), [old, v]),
                Use(OneRule(), [x, v]),
            ]);
        Formula goal = Formula.Equal(Plus(Occ(m, Int(0), n, v), One(old, v)), Plus(Occ(l, s, Plus(s, n), v), One(x, v)));
        return new StandardFact(
            "set swaps one count",
            "after set(p, x), x is counted once more, the item that was at p once less, and every other value the same",
            Formula.Implies(Formula.AllOf(given), goal),
            [start, step]);
    }

    public static string InstanceCertificate(DefinitionUse use)
    {
        ArgumentNullException.ThrowIfNull(use);
        var lines = new List<string> { ProofKernel.Header, "1 goal : " + Formula.Not(use.Instance).Text, "2 hyp 1 : " + use.Definition.Text };
        Formula current = use.Definition;
        int step = 2;
        foreach (Term value in use.Values)
        {
            current = Substitution.Replace(current.A, current.Head, value);
            step++;
            lines.Add(step.ToString(System.Globalization.CultureInfo.InvariantCulture) + " inst #" + (step - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + value.Text + " : " + current.Text);
        }

        lines.Add((step + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " contra #" + step.ToString(System.Globalization.CultureInfo.InvariantCulture) + " #1 : false");
        return string.Join('\n', lines);
    }

    public static IReadOnlyList<StandardStepResult> Check(CancellationToken cancellationToken)
    {
        var results = new List<StandardStepResult>();
        foreach (StandardFact fact in All)
        {
            foreach (StandardStep step in fact.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProofAttempt attempt = AutoProver.Prove(step.Goal, step.Assumptions, ProofKernel.DefaultStepBudget, AutoProver.DefaultWorkBudget, cancellationToken);
                if (!attempt.Found)
                {
                    results.Add(new StandardStepResult(fact.Name, step.Name, false, attempt.Reason));
                    continue;
                }

                KernelResult verdict = ProofKernel.Check(step.Goal.Text, [.. step.Assumptions.Select(static a => a.Text)], attempt.Certificate!);
                results.Add(new StandardStepResult(fact.Name, step.Name, verdict.IsAccepted, verdict.Reason));
                foreach (DefinitionUse use in step.Uses)
                {
                    KernelResult instance = ProofKernel.Check(use.Instance.Text, [use.Definition.Text], InstanceCertificate(use));
                    results.Add(new StandardStepResult(fact.Name, step.Name + " uses " + use.Instance.Text, instance.IsAccepted, instance.Reason));
                }
            }
        }

        return results;
    }
}
