using System.Globalization;

namespace Agni.Prover;

internal sealed partial class Refuter
{
    private const int MaxRounds = 8;

    private const int MaxInstances = 400;

    private const int MaxCongruence = 80;

    private void Witness(Queue<(int Step, Formula Fact)> queue, int step, Formula fact)
    {
        string name;
        do
        {
            witnesses++;
            name = "W" + witnesses.ToString(CultureInfo.InvariantCulture);
        }
        while (taken.Contains(name));

        taken.Add(name);
        Formula instance = Substitution.Replace(fact.A, fact.Head, Term.Name(name));
        queue.Enqueue((writer.Add("witness", CertificateWriter.Ref(step) + " " + name, instance), instance));
    }

    private bool Instantiate(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        if (branch.Universals.Count == 0 || branch.Rounds >= MaxRounds)
        {
            return false;
        }

        bool any = false;
        List<Term> ground = [.. branch.Ground.Values];
        foreach ((int step, Formula universal) in branch.Universals.ToList())
        {
            HashSet<string> binders = Binders(universal.A);
            foreach ((string head, int arity, int position, Term pattern) in Substitution.Patterns(universal.A, universal.Head))
            {
                foreach (Term candidate in ground)
                {
                    if (!Fits(candidate, head, arity, position, pattern))
                    {
                        continue;
                    }

                    Term value = candidate.Args[position];
                    if (Substitution.Mentions(value, binders) || branch.TextShifted.Contains(candidate.Text)
                        || !branch.Instances.Add(InstanceKey(step, universal, value)))
                    {
                        continue;
                    }

                    if (branch.Instances.Count > MaxInstances)
                    {
                        return any;
                    }

                    writer.Spend(1);
                    Formula instance = Substitution.Replace(universal.A, universal.Head, value);
                    queue.Enqueue((writer.Add("inst", CertificateWriter.Ref(step) + " " + value.Text, instance), instance));
                    any = true;
                }
            }
        }

        if (any)
        {
            branch.Rounds++;
        }

        return any;
    }

    private static bool Fits(Term candidate, string head, int arity, int position, Term pattern)
    {
        if (!string.Equals(candidate.Head, head, StringComparison.Ordinal) || candidate.Args.Count != arity)
        {
            return false;
        }

        for (int j = 0; j < arity; j++)
        {
            if (j != position && !candidate.Args[j].Equals(pattern.Args[j]))
            {
                return false;
            }
        }

        return true;
    }

    private static HashSet<string> Binders(Formula formula)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Formula>([formula]);
        while (stack.Count > 0)
        {
            Formula next = stack.Pop();
            if (next.IsQuantifier)
            {
                names.Add(next.Head);
            }

            foreach (Formula part in next.Parts)
            {
                stack.Push(part);
            }
        }

        return names;
    }

    private bool Congruence(Branch branch, Queue<(int Step, Formula Fact)> queue)
    {
        List<Term> apps = [.. branch.Ground.Values];
        for (int i = 0; i < apps.Count; i++)
        {
            for (int j = i + 1; j < apps.Count; j++)
            {
                if (OnlyDifference(apps[i], apps[j]) is not int position)
                {
                    continue;
                }

                string key = apps[i].Text + "=" + apps[j].Text + "@" + branch.Literals.Count.ToString(CultureInfo.InvariantCulture);
                if (branch.Seen.ContainsKey(Formula.Equal(apps[i], apps[j]).Text) || !branch.Tried.Add(key))
                {
                    continue;
                }

                if (branch.Tried.Count > MaxCongruence)
                {
                    return false;
                }

                Term a = apps[i].Args[position];
                Term b = apps[j].Args[position];
                if (!Entailed(branch, a, b) || !Entailed(branch, b, a))
                {
                    continue;
                }

                int equal = DeriveEqual(branch, a, b);
                Formula same = Formula.Equal(apps[i], apps[i]);
                int reflexive = writer.Add("refl", string.Empty, same);
                Formula target = Formula.Equal(apps[i], apps[j]);
                queue.Enqueue((writer.Add("subst", CertificateWriter.Ref(equal) + " " + CertificateWriter.Ref(reflexive), target), target));
                return true;
            }
        }

        return false;
    }

    private static int? OnlyDifference(Term first, Term second)
    {
        if (!string.Equals(first.Head, second.Head, StringComparison.Ordinal) || first.Args.Count != second.Args.Count)
        {
            return null;
        }

        int? position = null;
        for (int k = 0; k < first.Args.Count; k++)
        {
            if (first.Args[k].Equals(second.Args[k]))
            {
                continue;
            }

            if (position is not null)
            {
                return null;
            }

            position = k;
        }

        return position;
    }

    private bool Entailed(Branch branch, Term low, Term high)
    {
        var scratch = new CertificateWriter(int.MaxValue, Math.Max(writer.Remaining, 1), writer.CancellationToken);
        try
        {
            return new Elimination(scratch, products).Refute(branch.Literals.Append((0, Formula.Below(low, high)))) is not null;
        }
        catch (OutOfBudget)
        {
            return false;
        }
        finally
        {
            writer.Spend(scratch.Work);
        }
    }

    private int DeriveEqual(Branch branch, Term a, Term b)
    {
        Formula equal = Formula.Equal(a, b);
        Formula below = Formula.Below(a, b);
        Formula above = Formula.Below(b, a);
        int denied = writer.Add("assume", string.Empty, Formula.Not(equal));
        int split = writer.Add("neq", CertificateWriter.Ref(denied), Formula.Or(below, above));
        int first = writer.Add("assume", string.Empty, below);
        int firstFalse = new Elimination(writer, products).Refute(branch.Literals.Append((first, below)))
            ?? throw new OutOfBudget("the whole-number search could not repeat an equality it had found");
        int notBelow = writer.Add("close", CertificateWriter.Ref(first) + " " + CertificateWriter.Ref(firstFalse), Formula.Not(below));
        int second = writer.Add("or-elim", CertificateWriter.Ref(split) + " " + CertificateWriter.Ref(notBelow), above);
        int secondFalse = new Elimination(writer, products).Refute(branch.Literals.Append((second, above)))
            ?? throw new OutOfBudget("the whole-number search could not repeat an equality it had found");
        int notNot = writer.Add("close", CertificateWriter.Ref(denied) + " " + CertificateWriter.Ref(secondFalse), Formula.Not(Formula.Not(equal)));
        return writer.Add("notnot", CertificateWriter.Ref(notNot), equal);
    }
}
