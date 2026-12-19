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

    private Sym LemmaInput(CoreLocal parameter, PathState path)
    {
        Sym value = Fresh(parameter.Type, parameter.Name, path, 0);
        AssumeRange(parameter.RangeType, value, Formula.True, path);
        return value;
    }

    private void LemmaArguments(CoreCall call, CoreFunction lemma, List<Sym> values, PathState path)
    {
        for (int i = 0; i < lemma.Parameters.Count && i < values.Count; i++)
        {
            if (lemma.Parameters[i].RangeType is not { } rangeType)
            {
                continue;
            }

            Formula rule = RuleOf(rangeType, values[i], path) ?? Formula.False;
            string limit = "the value given for '" + lemma.Parameters[i].Name + "' may break the rule of its type " + rangeType
                + "; a lemma never runs, so each call must show that its inputs keep their rules";
            Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, call.Span, rule, path.Facts, limit));
        }
    }

    private void AssumeRange(string? rangeType, Sym value, Formula when, PathState path)
    {
        if (rangeType is null || when.Kind == FormulaKind.False)
        {
            return;
        }

        if (RuleOf(rangeType, value, path) is { } rule)
        {
            path.Assume(Formula.IfThen(when, rule));
        }
    }

    private Formula? RuleOf(string rangeType, Sym value, PathState path)
    {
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
                    return null;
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
            return null;
        }

        path.Facts = probe.Facts;
        path.Memo = probe.Memo;
        return Formula.AllOf(rules);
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
