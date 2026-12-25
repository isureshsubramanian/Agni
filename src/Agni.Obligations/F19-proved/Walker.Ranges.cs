using System.Numerics;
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

    private static Formula? FieldsWhen(Formula? outer, CoreDataType data, Term tag, CoreCase dataCase) =>
        outer is not { } when ? null
            : data.IsChoice ? Formula.Both(when, Formula.Equal(tag, Term.Number(dataCase.Index)))
            : when;

    private void LemmaArguments(CoreCall call, CoreFunction lemma, List<Sym> values, PathState path)
    {
        const string Never = "; a lemma never runs, so each call must show that its inputs keep their rules";
        for (int i = 0; i < lemma.Parameters.Count && i < values.Count; i++)
        {
            CoreLocal parameter = lemma.Parameters[i];
            string given = "the value given for '" + parameter.Name + "'";
            if (parameter.RangeType is { } rangeType)
            {
                Formula rule = RuleOf(rangeType, values[i], path) ?? Formula.False;
                Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, call.Span, rule, path.Facts, given + " may break the rule of its type " + rangeType + Never));
            }

            var rules = new List<(Formula Rule, string What)>();
            TypeRules(parameter.Type, values[i], given, Formula.True, 0, path, rules);
            ItemRules(parameter.RangeShape, values[i], given, Formula.True, path, rules);
            foreach ((Formula rule, string what) in rules)
            {
                Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, call.Span, rule, path.Facts, what + Never));
            }

            if (facts.UsesFunctions(lemma) && InputFits(values[i], path) is { Kind: not FormulaKind.True } fits)
            {
                Found.Add(new Obligation(function.Name, ObligationKind.ProofStep, null, null, call.Span, fits, path.Facts, given + Limits.NumberInProof));
            }
        }
    }

    private void ItemRules(CoreRangeShape? shape, Sym value, string where, Formula when, PathState path, List<(Formula Rule, string What)> rules)
    {
        ListSym? list = value as ListSym ?? (value as SetSym)?.Items;
        if (shape?.Argument(0) is not { } item || list?.MadeItems is not { } items)
        {
            return;
        }

        foreach (Sym made in items)
        {
            string place = "an item of " + where;
            if (item.Range is { } rangeType)
            {
                rules.Add((Formula.IfThen(when, RuleOf(rangeType, made, path) ?? Formula.False), place + " may break the rule of its type " + rangeType));
            }

            ItemRules(item, made, place, when, path, rules);
        }
    }

    private void TypeRules(CoreType type, Sym value, string where, Formula when, int depth, PathState path, List<(Formula Rule, string What)> rules)
    {
        if (type.Kind == CoreTypeKind.Byte)
        {
            Formula fits = value is IntSym number ? Ranges.Within(number.Term, BigInteger.Zero, 255) : Formula.False;
            rules.Add((Formula.IfThen(when, fits), where + " may not fit in a Byte (0 to 255)"));
            return;
        }

        if (depth >= 4 || type.Kind is not (CoreTypeKind.Record or CoreTypeKind.Choice) || program.FindDataType(type.Name) is not { } data || !HasFieldRules(data, depth))
        {
            return;
        }

        if (value is not DataSym made)
        {
            rules.Add((Formula.IfThen(when, Formula.False), where + " has fields with rules that cannot be followed here"));
            return;
        }

        foreach (CoreCase dataCase in data.Cases)
        {
            if (dataCase.Index >= made.Fields.Count)
            {
                continue;
            }

            Formula inCase = data.IsChoice ? Formula.Both(when, Formula.Equal(made.Tag, Term.Number(dataCase.Index))) : when;
            for (int j = 0; j < dataCase.Fields.Count && j < made.Fields[dataCase.Index].Count; j++)
            {
                CoreField field = dataCase.Fields[j];
                Sym inner = made.Fields[dataCase.Index][j];
                string place = "field " + field.Name + " of " + where;
                if (field.RangeType is { } rangeType)
                {
                    rules.Add((Formula.IfThen(inCase, RuleOf(rangeType, inner, path) ?? Formula.False), place + " may break the rule of its type " + rangeType));
                }

                TypeRules(field.Type, inner, place, inCase, depth + 1, path, rules);
                ItemRules(field.RangeShape, inner, place, inCase, path, rules);
            }
        }
    }

    private bool HasFieldRules(CoreDataType data, int depth) =>
        depth < 4 && data.Cases.SelectMany(static c => c.Fields).Any(f => f.RangeType is not null || (f.Type.Kind is CoreTypeKind.List or CoreTypeKind.Set && f.RangeShape is not null) || f.Type.Kind == CoreTypeKind.Byte
            || (f.Type.Kind is CoreTypeKind.Record or CoreTypeKind.Choice && program.FindDataType(f.Type.Name) is { } inner && HasFieldRules(inner, depth + 1)));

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

    private static bool ExactTextRule(Sym value, string limit) =>
        value is TextSym && string.Equals(limit, Limits.DecimalsAndText, StringComparison.Ordinal);

    private Formula? RuleOf(string rangeType, Sym value, PathState path)
    {
        if (BuiltInRules.IsBuiltIn(rangeType))
        {
            return Formula.True;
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

        if (rules.Count == 0 || probe.Limits.Skip(known).Any(limit => !ExactTextRule(value, limit)))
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
