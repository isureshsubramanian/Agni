using System.Collections.Immutable;
using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed record MeasureValue(
    Term Value,
    IReadOnlyList<Formula> Facts,
    IReadOnlyList<(string Key, Sym Value)> Calls,
    IReadOnlyList<string> Limits,
    IReadOnlyList<string> Trusting);

internal sealed partial class Walker
{
    private readonly HashSet<string> listsMadeInProof = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (CoreFunction Callee, List<Sym> Values, Formula Fits)> madeInProof = new(StringComparer.Ordinal);

    private List<string>? measuring;

    private bool realInputs;

    private bool LimitedToInt(PathState path) => !NeverRuns(path) || realInputs;

    private bool NeverRuns(PathState path) => Proving(path) || measuring is not null;

    private MeasureValue Measured(Func<PathState, Term> value, PathState path)
    {
        PathState probe = path.Copy();
        List<string>? outer = measuring;
        measuring = [];
        try
        {
            Term term = value(probe);
            return new MeasureValue(
                term,
                [.. probe.Facts.Skip(path.Facts.Count)],
                [.. probe.Memo.Where(call => !path.Memo.ContainsKey(call.Key)).OrderBy(static call => call.Key, StringComparer.Ordinal).Select(static call => (call.Key, call.Value))],
                [.. probe.Limits.Skip(path.Limits.Count)],
                measuring);
        }
        finally
        {
            measuring = outer;
        }
    }

    private void Recall(MeasureValue measure, PathState probe)
    {
        probe.Facts = probe.Facts.AddRange(measure.Facts);
        foreach (string limit in measure.Limits)
        {
            probe.Note(limit);
        }

        foreach ((string key, Sym value) in measure.Calls)
        {
            if (!probe.Memo.TryGetValue(key, out Sym? again))
            {
                probe.Memo = probe.Memo.SetItem(key, value);
            }
            else if (!ReferenceEquals(again, value) && (again, value) is (IntSym, IntSym) or (BoolSym, BoolSym))
            {
                probe.Assume(Same(again, value, probe));
            }
        }
    }

    private Formula InputsFit(List<Sym> values, PathState path) => Formula.AllOf([.. values.Select(v => InputFits(v, path))]);

    private Formula InputFits(Sym value, PathState path) => value switch
    {
        IntSym number => NumberFits(number.Term, path),
        DataSym data => FieldsFit(data, path),
        ListSym list => ItemsFit(list, path),
        SetSym set => ItemsFit(set.Items, path),
        _ => Formula.True,
    };

    private Formula FieldsFit(DataSym data, PathState path)
    {
        var parts = new List<Formula>();
        for (int i = 0; i < data.Fields.Count; i++)
        {
            Formula inCase = data.Type.IsChoice ? Formula.Equal(data.Tag, Term.Number(i)) : Formula.True;
            if (Logic.Value(inCase) is { } known)
            {
                if (!known)
                {
                    continue;
                }

                inCase = Formula.True;
            }

            parts.AddRange(data.Fields[i].Select(f => Formula.IfThen(inCase, InputFits(f, path))));
        }

        return Formula.AllOf(parts);
    }

    private Formula ItemsFit(ListSym list, PathState path)
    {
        if (list.Element.Kind != CoreTypeKind.IntType)
        {
            return Formula.True;
        }

        if (list.ItemsFit is { } known)
        {
            return known;
        }

        if (list.MadeItems is { } items)
        {
            return Formula.AllOf([.. items.Select(i => InputFits(i, path))]);
        }

        if (ResultFits(list.List.Text, path) is { } result)
        {
            return result;
        }

        Term k = Term.Name(names.Fresh("k"));
        return Formula.Forall(k.Text, Formula.IfThen(
            Formula.Both(Formula.AtMost(list.Start, k), Formula.Below(k, list.End)),
            Ranges.Int(At(list.List, k))));
    }

    private Formula NumberFits(Term term, PathState path)
    {
        if (IsKnownToFit(term, path))
        {
            return Formula.True;
        }

        bool learned = false;
        foreach (string name in Logic.SubTerms(term).Where(static t => t.Kind == TermKind.Name).Select(static t => t.Text).Distinct(StringComparer.Ordinal).ToList())
        {
            if (!listsMadeInProof.Contains(name) && ResultFits(name, path) is { } fits)
            {
                path.Assume(Formula.IfThen(fits, Ranges.Int(Term.Name(name))));
                learned = true;
            }
        }

        foreach (Term item in Logic.SubTerms(term).Where(static t => t.Kind == TermKind.Apply && t.Args is [{ Kind: TermKind.Name }, _]
            && string.Equals(t.Head, ItemName, StringComparison.Ordinal)).DistinctBy(static t => t.Text).ToList())
        {
            if (ResultFits(item.Args[0].Text, path) is { } fits)
            {
                Formula inside = Formula.Both(Formula.AtMost(Zero, item.Args[1]), Formula.Below(item.Args[1], Len(item.Args[0])));
                path.Assume(Formula.IfThen(Formula.Both(fits, inside), Ranges.Int(item)));
            }
        }

        return learned && IsKnownToFit(term, path) ? Formula.True : Ranges.Int(term);
    }

    private bool IsKnownToFit(Term term, PathState path)
    {
        var settled = new PathState(path.Locals, OutsideEndedProofs(path), path.Memo, path.Limits, path.AfterLoop);
        string range = Ranges.Int(term).Text;
        return (Interval(term, settled, []) is var (low, high) && low >= Ranges.Smallest && high <= Ranges.Largest)
            || settled.Facts.Any(f => string.Equals(f.Text, range, StringComparison.Ordinal));
    }

    private ImmutableList<Formula> OutsideEndedProofs(PathState path)
    {
        var assumed = new HashSet<Formula>(path.Lines.SelectMany(static l => l.Assumed), ReferenceEqualityComparer.Instance);
        if (proofEnds.Count == 0 && assumed.Count == 0)
        {
            return path.Facts;
        }

        var kept = new List<Formula>();
        var open = new Stack<int>();
        foreach (Formula fact in path.Facts)
        {
            if (proofStarts.ContainsKey(fact))
            {
                open.Push(kept.Count);
            }
            else if (proofEnds.ContainsKey(fact))
            {
                int from = open.Count > 0 ? open.Pop() : 0;
                kept.RemoveRange(from, kept.Count - from);
            }
            else if (!assumed.Contains(fact))
            {
                kept.Add(fact);
            }
        }

        return [.. kept];
    }

    private void MadeInProof(Sym result, CoreFunction callee, List<Sym> values, Formula fits)
    {
        switch (result)
        {
            case IntSym { Term.Kind: TermKind.Name } number:
                madeInProof.TryAdd(number.Term.Text, (callee, values, fits));
                break;
            case ListSym list:
                madeInProof.TryAdd(list.List.Text, (callee, values, fits));
                listsMadeInProof.Add(list.List.Text);
                break;
            case SetSym set:
                MadeInProof(set.Items, callee, values, fits);
                break;
            case DataSym data:
                foreach (Sym field in data.Fields.SelectMany(static c => c))
                {
                    MadeInProof(field, callee, values, fits);
                }

                break;
        }
    }

    private Formula? ResultFits(string name, PathState path)
    {
        if (!madeInProof.TryGetValue(name, out (CoreFunction Callee, List<Sym> Values, Formula Fits) made))
        {
            return null;
        }

        Trust(made.Callee, path);
        PromiseSite? outer = checking;
        checking = null;
        try
        {
            return Formula.AllOf([made.Fits, InheritedRequirements(made.Callee, made.Values, path), .. made.Callee.Promises.Where(static p => p.Kind == CorePromiseKind.Requires)
                .Select(p => Inline(p.Helper, made.Values, path))]);
        }
        finally
        {
            checking = outer;
        }
    }
}
