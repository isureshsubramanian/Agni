using System.Globalization;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int MostPropagationChecks = 4000;

    private const int MostAtoms = 8;

    private readonly Dictionary<RefutationKey, (bool Found, long Work)> refutations = [];

    private int propagationChecks;

    public int Searches { get; private set; }

    private bool Propagate(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        for (int i = 0; i < branch.Choices.Count; i++)
        {
            (int step, Formula choice) = branch.Choices[i];
            if (Holds(branch, choice.A, 0) || Holds(branch, choice.B, 0))
            {
                branch.Choices.RemoveAt(i);
                i--;
                continue;
            }

            if (Excluded(branch, choice.A) is int notA)
            {
                branch.Choices.RemoveAt(i);
                Push(queue, "or-elim", step, notA, choice.B);
                return true;
            }

            if (Excluded(branch, choice.B) is int notB)
            {
                branch.Choices.RemoveAt(i);
                Push(queue, "or-elim", step, notB, choice.A);
                return true;
            }
        }

        return FloatFacts(branch, queue, definite: true) || BitFacts(branch, queue);
    }

    private bool Holds(Branch branch, Formula side, int depth)
    {
        if (depth > MostAtoms)
        {
            return false;
        }

        switch (side.Kind)
        {
            case FormulaKind.True:
                return true;
            case FormulaKind.And:
                return Holds(branch, side.A, depth + 1) && Holds(branch, side.B, depth + 1);
            case FormulaKind.Or:
                return Holds(branch, side.A, depth + 1) || Holds(branch, side.B, depth + 1);
            case FormulaKind.AtMost or FormulaKind.Below:
                return Impossible(branch, [Formula.Not(side)]);
            case FormulaKind.Equal:
                return Impossible(branch, [Formula.Below(side.Left, side.Right)]) && Impossible(branch, [Formula.Below(side.Right, side.Left)]);
            case FormulaKind.Not when side.A.Kind == FormulaKind.Not:
                return Holds(branch, side.A.A, depth + 1);
            case FormulaKind.Not when Atoms(side.A) is { } atoms:
                return Impossible(branch, atoms);
            default:
                return false;
        }
    }

    private bool Impossible(Branch branch, List<Formula> atoms)
    {
        if (propagationChecks >= MostPropagationChecks)
        {
            return false;
        }

        string key = "impossible|" + string.Join("|", atoms.Select(static a => a.Text)) + "|" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture);
        if (!branch.Checked.Add(key))
        {
            return false;
        }

        propagationChecks++;
        return Contradicts(Nearby(branch, atoms).Concat(atoms.Select(static a => (0, a))));
    }

    private bool Contradicts(IEnumerable<(int Step, Formula Fact)> literals)
    {
        List<(int Step, Formula Fact)> facts = [.. literals.Where(static literal => LinearForm.IsLiteral(literal.Fact))];
        var key = new RefutationKey([.. facts.Select(static fact => fact.Fact)], products.Count);
        long allowance = Math.Max(writer.Remaining, 1);
        if (refutations.TryGetValue(key, out (bool Found, long Work) known) && known.Work <= allowance)
        {
            writer.Spend(known.Work);
            return known.Found;
        }

        Searches++;
        var scratch = new CertificateWriter(int.MaxValue, allowance, writer.CancellationToken);
        bool found;
        try
        {
            found = new Elimination(scratch, products).Refute(facts) is not null;
        }
        catch (OutOfBudget)
        {
            found = false;
        }
        finally
        {
            writer.Spend(scratch.Work);
        }

        refutations[key] = (found, scratch.Work);
        return found;
    }

    private int? Excluded(Branch branch, Formula side)
    {
        if (side.Kind == FormulaKind.Not && Atoms(side.A) is { } needed)
        {
            return Denied(branch, side, needed);
        }

        if (Atoms(side) is not { } atoms || !Impossible(branch, atoms))
        {
            return null;
        }

        int assumed = writer.Add("assume", string.Empty, side);
        var steps = new List<(int Step, Formula Fact)>();
        Split(assumed, side, steps);
        int contradiction = new Elimination(writer, products).Refute(Nearby(branch, steps.Select(static s => s.Fact)).Concat(steps))
            ?? throw new OutOfBudget("the whole-number search could not repeat a contradiction it had found");
        return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(side));
    }

    private int? Denied(Branch branch, Formula side, List<Formula> needed)
    {
        foreach (Formula atom in needed)
        {
            if (!Entailed(branch, atom))
            {
                return null;
            }
        }

        int shown = Show(branch, side.A);
        int assumed = writer.Add("assume", string.Empty, side);
        int contradiction = writer.Add("contra", CertificateWriter.Ref(shown) + " " + CertificateWriter.Ref(assumed), Formula.False);
        return writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(side));
    }

    private bool Entailed(Branch branch, Formula atom) => atom.Kind switch
    {
        FormulaKind.Equal => Impossible(branch, [Formula.Below(atom.Left, atom.Right)]) && Impossible(branch, [Formula.Below(atom.Right, atom.Left)]),
        FormulaKind.Not => Impossible(branch, [atom.A]),
        _ => Impossible(branch, [Formula.Not(atom)]),
    };

    private int Show(Branch branch, Formula fact)
    {
        if (fact.Kind == FormulaKind.And)
        {
            int left = Show(branch, fact.A);
            int right = Show(branch, fact.B);
            return writer.Add("and-intro", CertificateWriter.Ref(left) + " " + CertificateWriter.Ref(right), fact);
        }

        if (fact.Kind == FormulaKind.Equal)
        {
            return DeriveEqual(branch, fact.Left, fact.Right);
        }

        Formula denial = fact.Kind == FormulaKind.Not ? fact.A : Formula.Not(fact);
        int assumed = writer.Add("assume", string.Empty, denial);
        int contradiction = new Elimination(writer, products).Refute(Nearby(branch, [denial]).Append((assumed, denial)))
            ?? throw new OutOfBudget("the whole-number search could not repeat a contradiction it had found");
        int closed = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(contradiction), Formula.Not(denial));
        return fact.Kind == FormulaKind.Not ? closed : writer.Add("notnot", CertificateWriter.Ref(closed), fact);
    }

    private static List<(int Step, Formula Fact)> Nearby(Branch branch, IEnumerable<Formula> start)
    {
        var names = new HashSet<string>(start.SelectMany(Logic.NamesOf), StringComparer.Ordinal);
        var chosen = new List<(int Step, Formula Fact)>();
        var waiting = new List<((int Step, Formula Fact) Literal, HashSet<string> Names)>();
        foreach ((int Step, Formula Fact) literal in branch.Literals)
        {
            var own = new HashSet<string>(Logic.NamesOf(literal.Fact), StringComparer.Ordinal);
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
                if (waiting[i].Names.Overlaps(names))
                {
                    chosen.Add(waiting[i].Literal);
                    names.UnionWith(waiting[i].Names);
                    waiting.RemoveAt(i);
                    grew = true;
                }
            }
        }

        return chosen;
    }

    private void Split(int step, Formula fact, List<(int Step, Formula Fact)> steps)
    {
        if (fact.Kind != FormulaKind.And)
        {
            steps.Add((step, fact));
            return;
        }

        Split(writer.Add("and-elim", CertificateWriter.Ref(step), fact.A), fact.A, steps);
        Split(writer.Add("and-elim", CertificateWriter.Ref(step), fact.B), fact.B, steps);
    }

    private static List<Formula>? Atoms(Formula formula)
    {
        var atoms = new List<Formula>();
        return Collect(formula, atoms) && atoms.Count <= MostAtoms ? atoms : null;
    }

    private static bool Collect(Formula formula, List<Formula> atoms)
    {
        switch (formula.Kind)
        {
            case FormulaKind.And:
                return Collect(formula.A, atoms) && Collect(formula.B, atoms) && atoms.Count <= MostAtoms;
            case FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below:
                atoms.Add(formula);
                return true;
            case FormulaKind.Not when formula.A.Kind is FormulaKind.AtMost or FormulaKind.Below:
                atoms.Add(formula);
                return true;
            default:
                return false;
        }
    }
}
