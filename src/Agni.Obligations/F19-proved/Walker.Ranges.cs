using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private const int MostRangeParents = 32;

    private const int DeepestRuleCall = 16;

    private readonly List<string> insideRule = [];

    private HashSet<string>? ruleHelpers;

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

                insideRule.Add(range.Helper);
                try
                {
                    rules.Add(Inline(range.Helper, [value], probe));
                }
                finally
                {
                    insideRule.RemoveAt(insideRule.Count - 1);
                }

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

    private Sym? RuleCall(CoreCall call, CoreFunction callee, List<Sym> values, PathState path)
    {
        ruleHelpers ??= new HashSet<string>(program.RangeTypes.Select(static r => r.Helper), StringComparer.Ordinal);
        if (insideRule.Count == 0 && !ruleHelpers.Contains(callee.Name))
        {
            return null;
        }

        if (callee.Promises.Count > 0 || callee.IsAsync || callee.TypeParameters.Count > 0
            || callee.ReturnType.Kind is not (CoreTypeKind.Bool or CoreTypeKind.IntType)
            || values.Count != callee.Parameters.Count || callee.Parameters.Any(static p => p.IsChangeable)
            || call.Arguments.Any(static a => a is CoreRef))
        {
            return null;
        }

        if (insideRule.Contains(callee.Name, StringComparer.Ordinal) || insideRule.Count >= DeepestRuleCall)
        {
            path.Note(Limits.RuleCycle);
            return null;
        }

        var probe = new PathState(path.Locals, path.Facts, path.Memo, [], path.AfterLoop);
        Formula? outerWhen = rangeWhen;
        PromiseSite? outerSite = checking;
        rangeWhen = null;
        checking = null;
        insideRule.Add(callee.Name);
        Sym? value;
        try
        {
            value = InlineValue(callee.Name, values, probe);
        }
        finally
        {
            insideRule.RemoveAt(insideRule.Count - 1);
            rangeWhen = outerWhen;
            checking = outerSite;
        }

        if (value is not (BoolSym or IntSym) || probe.Limits.Count > 0)
        {
            return null;
        }

        path.Facts = probe.Facts;
        path.Memo = probe.Memo;
        return value;
    }

    private CoreRangeType? FindRange(string name) =>
        program.RangeTypes.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal));
}
