namespace Agni.Prover;

public static class Substitution
{
    public static Formula Replace(Formula formula, string name, Term value)
    {
        ArgumentNullException.ThrowIfNull(formula);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);
        return formula.Kind switch
        {
            FormulaKind.True or FormulaKind.False or FormulaKind.Name => formula,
            FormulaKind.Not => Formula.Not(Replace(formula.A, name, value)),
            FormulaKind.And => Formula.And(Replace(formula.A, name, value), Replace(formula.B, name, value)),
            FormulaKind.Or => Formula.Or(Replace(formula.A, name, value), Replace(formula.B, name, value)),
            FormulaKind.Implies => Formula.Implies(Replace(formula.A, name, value), Replace(formula.B, name, value)),
            FormulaKind.Equal => Formula.Equal(Replace(formula.Left, name, value), Replace(formula.Right, name, value)),
            FormulaKind.AtMost => Formula.AtMost(Replace(formula.Left, name, value), Replace(formula.Right, name, value)),
            FormulaKind.Below => Formula.Below(Replace(formula.Left, name, value), Replace(formula.Right, name, value)),
            FormulaKind.Forall when !string.Equals(formula.Head, name, StringComparison.Ordinal) => Formula.Forall(formula.Head, Replace(formula.A, name, value)),
            FormulaKind.Exists when !string.Equals(formula.Head, name, StringComparison.Ordinal) => Formula.Exists(formula.Head, Replace(formula.A, name, value)),
            _ => formula,
        };
    }

    public static Term Replace(Term term, string name, Term value)
    {
        ArgumentNullException.ThrowIfNull(term);
        return term.Kind switch
        {
            TermKind.Number => term,
            TermKind.Name => string.Equals(term.Head, name, StringComparison.Ordinal) ? value : term,
            TermKind.Apply => Term.Apply(term.Head, [.. term.Args.Select(a => Replace(a, name, value))]),
            _ => Term.Exact(term.Kind, Replace(term.Args[0], name, value), Replace(term.Args[1], name, value)),
        };
    }

    public static bool Mentions(Term term, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(term);
        ArgumentNullException.ThrowIfNull(names);
        return term.Kind == TermKind.Name ? names.Contains(term.Head) : term.Args.Any(a => Mentions(a, names));
    }

    public static bool Mentions(Formula formula, string name)
    {
        ArgumentNullException.ThrowIfNull(formula);
        var names = new HashSet<string>(StringComparer.Ordinal) { name };
        return formula.Terms.Any(t => Mentions(t, names))
            || (formula.Kind == FormulaKind.Name && string.Equals(formula.Head, name, StringComparison.Ordinal))
            || formula.Parts.Any(p => Mentions(p, name));
    }

    public static IEnumerable<Term> Ground(Formula formula)
    {
        ArgumentNullException.ThrowIfNull(formula);
        var found = new List<Term>();
        Gather(formula, new HashSet<string>(StringComparer.Ordinal), found);
        return found;
    }

    private static void Gather(Formula formula, HashSet<string> bound, List<Term> found)
    {
        if (formula.IsQuantifier)
        {
            bool added = bound.Add(formula.Head);
            Gather(formula.A, bound, found);
            if (added)
            {
                bound.Remove(formula.Head);
            }

            return;
        }

        foreach (Term term in formula.Terms.SelectMany(Logic.SubTerms))
        {
            if (term.Kind == TermKind.Apply && (bound.Count == 0 || !Mentions(term, bound)))
            {
                found.Add(term);
            }
        }

        foreach (Formula part in formula.Parts)
        {
            Gather(part, bound, found);
        }
    }

    public static IEnumerable<(string Head, int Arity, int Position, Term Pattern)> Patterns(Formula body, string name)
    {
        ArgumentNullException.ThrowIfNull(body);
        var bound = new HashSet<string>(StringComparer.Ordinal) { name };
        var found = new List<(string, int, int, Term)>();
        Collect(body, name, bound, found);
        return found;
    }

    private static void Collect(Formula formula, string name, HashSet<string> bound, List<(string, int, int, Term)> found)
    {
        if (formula.IsQuantifier)
        {
            if (string.Equals(formula.Head, name, StringComparison.Ordinal))
            {
                return;
            }

            bool added = bound.Add(formula.Head);
            Collect(formula.A, name, bound, found);
            if (added)
            {
                bound.Remove(formula.Head);
            }

            return;
        }

        foreach (Term term in formula.Terms.SelectMany(Logic.SubTerms))
        {
            if (term.Kind != TermKind.Apply)
            {
                continue;
            }

            for (int i = 0; i < term.Args.Count; i++)
            {
                if (term.Args[i].Kind != TermKind.Name || !string.Equals(term.Args[i].Head, name, StringComparison.Ordinal))
                {
                    continue;
                }

                bool othersFree = true;
                for (int j = 0; j < term.Args.Count; j++)
                {
                    if (j != i && Mentions(term.Args[j], bound))
                    {
                        othersFree = false;
                    }
                }

                if (othersFree && !found.Exists(f => f.Item4.Equals(term) && f.Item3 == i))
                {
                    found.Add((term.Head, term.Args.Count, i, term));
                }
            }
        }

        foreach (Formula part in formula.Parts)
        {
            Collect(part, name, bound, found);
        }
    }
}
