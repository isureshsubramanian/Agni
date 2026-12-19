using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private const int MostRangeParents = 32;

    private Formula? rangeWhen;

    private Sym FreshReal(CoreType type, string? rangeType, string hint, PathState path)
    {
        Formula? outer = rangeWhen;
        rangeWhen = Formula.True;
        Sym value;
        try
        {
            value = Fresh(type, hint, path, 0);
        }
        finally
        {
            rangeWhen = outer;
        }

        AssumeRange(rangeType, value, Formula.True, path);
        return value;
    }

    private Formula? FieldsWhen(CoreDataType data, Term tag, CoreCase dataCase) =>
        rangeWhen is not { } when ? null
            : data.IsChoice ? Formula.Both(when, Formula.Equal(tag, Term.Number(dataCase.Index)))
            : when;

    private void AssumeRange(string? rangeType, Sym value, Formula when, PathState path)
    {
        if (rangeType is null || when.Kind == FormulaKind.False)
        {
            return;
        }

        PathState probe = path.Copy();
        int known = probe.Limits.Count;
        var rules = new List<Formula>();
        Formula? outerWhen = rangeWhen;
        PromiseSite? outerSite = checking;
        rangeWhen = null;
        checking = null;
        try
        {
            CoreRangeType? range = FindRange(rangeType);
            for (int steps = 0; range is not null && steps < MostRangeParents; steps++)
            {
                if (facts.Find(range.Helper) is null)
                {
                    return;
                }

                rules.Add(Inline(range.Helper, [value], probe));
                range = range.Parent is { } parent ? FindRange(parent) : null;
            }
        }
        finally
        {
            rangeWhen = outerWhen;
            checking = outerSite;
        }

        if (probe.Limits.Count > known || rules.Count == 0)
        {
            return;
        }

        path.Facts = probe.Facts;
        path.Memo = probe.Memo;
        path.Assume(Formula.IfThen(when, Formula.AllOf(rules)));
    }

    private CoreRangeType? FindRange(string name) =>
        program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal));
}
