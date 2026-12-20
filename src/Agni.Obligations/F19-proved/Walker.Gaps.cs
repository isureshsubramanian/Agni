using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private string? PathLimit(PathState path, int known, IEnumerable<string> used)
    {
        string? first = path.Limits.Count > known ? path.Limits[known] : path.Limits.FirstOrDefault();
        if (first is not Limits.Loop || FromLoop(used, path))
        {
            return first;
        }

        IEnumerable<string> rest = path.Limits.Count > known ? path.Limits.Skip(known) : path.Limits;
        return rest.FirstOrDefault(static l => l is not Limits.Loop);
    }

    private bool FromLoop(IEnumerable<string> used, PathState path)
    {
        if (names.Looped.Count == 0)
        {
            return false;
        }

        var reached = new HashSet<string>(used, StringComparer.Ordinal);
        if (reached.Overlaps(names.Looped))
        {
            return true;
        }

        var waiting = path.Facts.SelectMany(Conjuncts).Where(f => !names.LoopTests.Contains(f.Text))
            .Select(static f => Logic.NamesOf(f).ToHashSet(StringComparer.Ordinal)).Where(static n => n.Count > 1).ToList();
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                if (!waiting[i].Overlaps(reached))
                {
                    continue;
                }

                reached.UnionWith(waiting[i]);
                waiting.RemoveAt(i);
                grew = true;
                if (reached.Overlaps(names.Looped))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void LoopTest(Formula condition)
    {
        foreach (Formula fact in Conjuncts(condition).Prepend(condition))
        {
            names.LoopTests.Add(fact.Text);
        }
    }

    private void LoopFacts(PathState path, int from)
    {
        foreach (Formula fact in path.Facts.Skip(from).SelectMany(static f => Conjuncts(f).Prepend(f)))
        {
            names.LoopTests.Add(fact.Text);
        }
    }

    private void Produced(Sym result, (string Name, bool Package) producer)
    {
        switch (result)
        {
            case IntSym { Term.Kind: TermKind.Name } number:
                names.Producers.TryAdd(number.Term.Text, producer);
                break;
            case DataSym data:
                foreach (Sym field in data.Fields.SelectMany(static c => c))
                {
                    Produced(field, producer);
                }

                break;
        }
    }

    private string? Unbounded(Formula goal, PathState path)
    {
        if (names.Producers.Count == 0)
        {
            return null;
        }

        foreach (Formula part in Conjuncts(goal))
        {
            if (part.Kind is not (FormulaKind.AtMost or FormulaKind.Below))
            {
                continue;
            }

            if (part.Left.Kind == TermKind.Name && part.Right.IsNumber
                && names.Producers.TryGetValue(part.Left.Text, out (string Name, bool Package) above)
                && !Bounded(part.Left.Text, upper: true, path))
            {
                return Gap(above, "upper");
            }

            if (part.Right.Kind == TermKind.Name && part.Left.IsNumber
                && names.Producers.TryGetValue(part.Right.Text, out (string Name, bool Package) below)
                && !Bounded(part.Right.Text, upper: false, path))
            {
                return Gap(below, "lower");
            }
        }

        return null;
    }

    private static string Gap((string Name, bool Package) producer, string side) =>
        producer.Package
            ? "it depends on what " + producer.Name + " returns, which has no known " + side + " limit: no Proved promise of the package gives one (a promise the package did not prove is not used); check the value before the call, for example with an 'if'"
            : "it depends on what " + producer.Name + " returns, which has no known " + side + " limit: no promise of " + producer.Name
                + " gives one; add an 'ensures' with " + (side == "upper" ? "an" : "a") + " " + side + " limit on the result to " + producer.Name;

    private static bool Bounded(string name, bool upper, PathState path)
    {
        foreach (Formula fact in path.Facts.SelectMany(Conjuncts))
        {
            if (!Logic.NamesOf(fact).Contains(name, StringComparer.Ordinal))
            {
                continue;
            }

            if (fact.Kind is FormulaKind.AtMost or FormulaKind.Below)
            {
                if (fact.Left.Kind == TermKind.Name && string.Equals(fact.Left.Text, name, StringComparison.Ordinal) && fact.Right.IsNumber)
                {
                    if (upper && fact.Right.Value < Ranges.Largest)
                    {
                        return true;
                    }

                    continue;
                }

                if (fact.Right.Kind == TermKind.Name && string.Equals(fact.Right.Text, name, StringComparison.Ordinal) && fact.Left.IsNumber)
                {
                    if (!upper && fact.Left.Value > Ranges.Smallest)
                    {
                        return true;
                    }

                    continue;
                }
            }

            return true;
        }

        return false;
    }

    private static IEnumerable<Formula> Conjuncts(Formula formula)
    {
        if (formula.Kind == FormulaKind.And)
        {
            foreach (Formula part in formula.Parts.SelectMany(Conjuncts))
            {
                yield return part;
            }
        }
        else
        {
            yield return formula;
        }
    }
}
