using System.Numerics;
using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private const int MaxTermText = 2000;

    private Formula Truth(CoreExpression expression, Dictionary<int, Sym>? scope, PathState path, bool promise) =>
        AsFormula(Eval(expression, scope, path, promise), path);

    private Formula AsFormula(Sym value, PathState path)
    {
        if (value is BoolSym truth)
        {
            return truth.Formula;
        }

        path.Note(Limits.Unknown);
        return Formula.Name(names.Fresh("p_unknown"));
    }

    private Term AsTerm(Sym value, PathState path)
    {
        if (value is IntSym number)
        {
            return number.Term;
        }

        path.Note(Limits.Unknown);
        return Term.Name(names.Fresh("unknown"));
    }

    private Sym Eval(CoreExpression expression, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        switch (expression)
        {
            case CoreConstant constant:
                return constant.Value switch
                {
                    long whole => new IntSym(Term.Number(whole)),
                    byte small => new IntSym(Term.Number(small)),
                    bool truth => new BoolSym(truth ? Formula.True : Formula.False),
                    _ => Constant(constant.Type, constant.Value),
                };
            case CoreRead read:
                return Read(read.Local, scope, path);
            case CoreRef reference:
                return Read(reference.Local, scope, path);
            case CorePrimitive primitive:
                return Primitive(primitive, scope, path, promise);
            case CoreCall call:
                return Call(call, scope, path, promise);
            case CoreChoose choose:
                return Choose(choose, scope, path, promise);
            case CoreConstruct construct:
                return Construct(construct, scope, path, promise);
            case CoreIsCase isCase:
            {
                Sym value = Eval(isCase.Value, scope, path, promise);
                if (value is DataSym data && data.Type.FindCase(isCase.Case) is { } found)
                {
                    return new BoolSym(data.Type.IsChoice ? Formula.Equal(data.Tag, Term.Number(found.Index)) : Formula.True);
                }

                path.Note(Limits.Unknown);
                return Fresh(CoreType.Bool, "is_" + isCase.Case.ToLowerInvariant(), path, 0);
            }

            case CoreGetField field:
            {
                Sym value = Eval(field.Value, scope, path, promise);
                if (value is DataSym data && data.Type.FindCase(field.Case) is { } found && field.Field < data.Fields[found.Index].Count)
                {
                    return data.Fields[found.Index][field.Field];
                }

                return Fresh(field.Type, "field", path, 0);
            }

            case CoreForeignCall foreign:
                foreach (CoreExpression argument in foreign.Arguments)
                {
                    Eval(argument, scope, path, promise);
                }

                path.Note(Limits.Foreign);
                return Fresh(foreign.Type, "dotnet", path, 0);
            case CoreAwait awaited:
                return Eval(awaited.Call, scope, path, promise);
            default:
                path.Note(Limits.Unknown);
                return Fresh(expression.Type, "unknown", path, 0);
        }
    }

    private Sym Read(CoreLocal local, Dictionary<int, Sym>? scope, PathState path)
    {
        if (scope is not null)
        {
            if (scope.TryGetValue(local.Index, out Sym? held))
            {
                return held;
            }

            Sym made = Fresh(local.Type, local.Name, path, 0);
            scope[local.Index] = made;
            return made;
        }

        if (path.Locals.TryGetValue(local.Index, out Sym? value))
        {
            return value;
        }

        Sym fresh = Fresh(local.Type, local.Name, path, 0);
        path.Locals = path.Locals.SetItem(local.Index, fresh);
        return fresh;
    }

    private Sym Primitive(CorePrimitive primitive, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var values = new List<Sym>();
        foreach (CoreExpression argument in primitive.Arguments)
        {
            values.Add(Eval(argument, scope, path, promise));
        }

        CoreTypeKind operand = primitive.Arguments.Count > 0 ? primitive.Arguments[0].Type.Kind : CoreTypeKind.Nothing;
        switch (primitive.Operation)
        {
            case CoreOperation.AddInt or CoreOperation.SubtractInt or CoreOperation.MultiplyInt or CoreOperation.NegateInt or CoreOperation.DivideInt:
            {
                Term value = Arithmetic(primitive.Operation, values, path);
                if (value.Text.Length > MaxTermText)
                {
                    path.Note(Limits.TooLarge);
                    value = Term.Name(names.Fresh("large"));
                }

                if (!promise)
                {
                    Overflow(primitive, value, path);
                }

                return new IntSym(value);
            }

            case CoreOperation.RemainderInt:
            {
                Term left = AsTerm(values[0], path);
                Term right = AsTerm(values[1], path);
                if (!right.IsNumber)
                {
                    path.Note(Limits.Division);
                }

                return new IntSym(Term.Remainder(left, right));
            }

            case CoreOperation.ByteToInt:
                return values[0];
            case CoreOperation.Not:
                return new BoolSym(Formula.Negate(AsFormula(values[0], path)));
            case CoreOperation.Equal or CoreOperation.NotEqual:
            {
                Formula same = operand switch
                {
                    CoreTypeKind.IntType or CoreTypeKind.Byte => Formula.Equal(AsTerm(values[0], path), AsTerm(values[1], path)),
                    CoreTypeKind.Bool => Formula.Same(AsFormula(values[0], path), AsFormula(values[1], path)),
                    _ => Same(values[0], values[1], path),
                };
                return new BoolSym(primitive.Operation == CoreOperation.Equal ? same : Formula.Negate(same));
            }

            case CoreOperation.Less or CoreOperation.LessEqual or CoreOperation.Greater or CoreOperation.GreaterEqual
                when operand is CoreTypeKind.IntType or CoreTypeKind.Byte:
            {
                Term left = AsTerm(values[0], path);
                Term right = AsTerm(values[1], path);
                return new BoolSym(primitive.Operation switch
                {
                    CoreOperation.Less => Formula.Below(left, right),
                    CoreOperation.LessEqual => Formula.AtMost(left, right),
                    CoreOperation.Greater => Formula.Below(right, left),
                    _ => Formula.AtMost(right, left),
                });
            }

            case CoreOperation.BitAnd or CoreOperation.BitOr or CoreOperation.BitXor or CoreOperation.BitNot
                or CoreOperation.ShiftLeft or CoreOperation.ShiftRight:
                path.Note(Limits.Bits);
                return Fresh(primitive.Type, "bits", path, 0);
            case CoreOperation.ListMake or CoreOperation.ListLength or CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListPush
                or CoreOperation.MapMake or CoreOperation.MapLength or CoreOperation.MapGet or CoreOperation.MapSet or CoreOperation.MapContains:
                path.Note(Limits.Collections);
                return Fresh(primitive.Type, "collection", path, 0);
            case CoreOperation.Print:
                return NothingSym.Value;
            default:
                path.Note(Limits.DecimalsAndText);
                return Fresh(primitive.Type, "value", path, 0);
        }
    }

    private Term Arithmetic(CoreOperation operation, List<Sym> values, PathState path)
    {
        Term left = AsTerm(values[0], path);
        if (operation == CoreOperation.NegateInt)
        {
            return Term.Subtract(Term.Number(BigInteger.Zero), left);
        }

        Term right = AsTerm(values[1], path);
        switch (operation)
        {
            case CoreOperation.AddInt:
                return Term.Add(left, right);
            case CoreOperation.SubtractInt:
                return Term.Subtract(left, right);
            case CoreOperation.MultiplyInt:
                if (!left.IsNumber && !right.IsNumber)
                {
                    path.Note(Limits.NonLinear);
                }

                return Term.Multiply(left, right);
            default:
                if (!right.IsNumber)
                {
                    path.Note(Limits.Division);
                }

                return Term.Divide(left, right);
        }
    }

    private Formula Same(Sym left, Sym right, PathState path)
    {
        switch (left, right)
        {
            case (IntSym a, IntSym b):
                return Formula.Equal(a.Term, b.Term);
            case (BoolSym a, BoolSym b):
                return Formula.Same(a.Formula, b.Formula);
            case (NothingSym, NothingSym):
                return Formula.True;
            case (DataSym a, DataSym b) when string.Equals(a.Type.Name, b.Type.Name, StringComparison.Ordinal):
            {
                var parts = new List<Formula>();
                if (a.Type.IsChoice)
                {
                    parts.Add(Formula.Equal(a.Tag, b.Tag));
                }

                for (int c = 0; c < a.Type.Cases.Count; c++)
                {
                    var fields = new List<Formula>();
                    for (int f = 0; f < a.Fields[c].Count; f++)
                    {
                        fields.Add(Same(a.Fields[c][f], b.Fields[c][f], path));
                    }

                    Formula all = Formula.AllOf(fields);
                    parts.Add(a.Type.IsChoice ? Formula.IfThen(Formula.Equal(a.Tag, Term.Number(c)), all) : all);
                }

                return Formula.AllOf(parts);
            }

            case (OpaqueSym a, OpaqueSym b) when a.Id == b.Id && a.Type.Kind != CoreTypeKind.FloatType:
                return Formula.True;
            default:
                path.Note(left is OpaqueSym { Type.Kind: CoreTypeKind.List or CoreTypeKind.Map } ? Limits.Collections : Limits.DecimalsAndText);
                return Formula.Name(names.Fresh("p_same"));
        }
    }

    private Sym Choose(CoreChoose choose, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        Formula condition = Truth(choose.Condition, scope, path, promise);
        Formula otherwise = Formula.Negate(condition);
        Sym whenTrue = Under(condition, choose.WhenTrue, scope, path, promise);
        Sym whenFalse = Under(otherwise, choose.WhenFalse, scope, path, promise);
        if (choose.Type.Kind == CoreTypeKind.Bool)
        {
            return new BoolSym(Formula.Either(
                Formula.Both(condition, AsFormula(whenTrue, path)),
                Formula.Both(otherwise, AsFormula(whenFalse, path))));
        }

        return Merge(condition, whenTrue, whenFalse, choose.Type, path);
    }

    private Sym Under(Formula condition, CoreExpression expression, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var saved = path.Facts;
        path.Facts = saved.Add(condition);
        Sym value = Eval(expression, scope, path, promise);
        var added = path.Facts.Skip(saved.Count + 1).ToList();
        path.Facts = saved;
        path.Assume(Formula.IfThen(condition, Formula.AllOf(added)));
        return value;
    }

    private Sym Merge(Formula condition, Sym whenTrue, Sym whenFalse, CoreType type, PathState path)
    {
        switch (whenTrue, whenFalse)
        {
            case (IntSym a, IntSym b):
            {
                if (a.Term.Equals(b.Term))
                {
                    return a;
                }

                Term merged = Term.Name(names.Fresh("pick"));
                path.Assume(Formula.IfThen(condition, Formula.Equal(merged, a.Term)));
                path.Assume(Formula.IfThen(Formula.Negate(condition), Formula.Equal(merged, b.Term)));
                return new IntSym(merged);
            }

            case (BoolSym a, BoolSym b):
                return new BoolSym(Formula.Either(Formula.Both(condition, a.Formula), Formula.Both(Formula.Negate(condition), b.Formula)));
            case (DataSym a, DataSym b) when string.Equals(a.Type.Name, b.Type.Name, StringComparison.Ordinal):
            {
                Term tag = ((IntSym)Merge(condition, new IntSym(a.Tag), new IntSym(b.Tag), CoreType.IntType, path)).Term;
                var fields = new List<IReadOnlyList<Sym>>();
                for (int c = 0; c < a.Fields.Count; c++)
                {
                    var merged = new List<Sym>();
                    for (int f = 0; f < a.Fields[c].Count; f++)
                    {
                        merged.Add(Merge(condition, a.Fields[c][f], b.Fields[c][f], a.Type.Cases[c].Fields[f].Type, path));
                    }

                    fields.Add(merged);
                }

                return new DataSym(a.Type, tag, fields);
            }

            case (OpaqueSym a, OpaqueSym b) when a.Id == b.Id:
                return a;
            case (NothingSym, NothingSym):
                return NothingSym.Value;
            default:
                return Fresh(type, "pick", path, 0);
        }
    }

    private Sym Construct(CoreConstruct construct, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var values = construct.Fields.Select(f => Eval(f, scope, path, promise)).ToList();
        if (program.FindDataType(construct.Type.Name) is not { } data || data.FindCase(construct.Case) is not { } made)
        {
            path.Note(Limits.Unknown);
            return Fresh(construct.Type, "made", path, 0);
        }

        var fields = new List<IReadOnlyList<Sym>>();
        foreach (CoreCase dataCase in data.Cases)
        {
            fields.Add(dataCase.Index == made.Index
                ? values
                : [.. dataCase.Fields.Select(f => Fresh(f.Type, "unused_" + f.Name, path, 1))]);
        }

        return new DataSym(data, Term.Number(made.Index), fields);
    }

    private Sym Call(CoreCall call, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var values = call.Arguments.Select(a => Eval(a, scope, path, promise)).ToList();
        if (CoreWalk.IsPromiseHelper(call.Function))
        {
            return new BoolSym(Inline(call.Function, values, path));
        }

        if (call.Function.StartsWith(CoreDataNames.EqualsPrefix, StringComparison.Ordinal) && values.Count == 2)
        {
            return new BoolSym(Same(values[0], values[1], path));
        }

        if (facts.Find(call.Function) is not { } callee || CoreDataNames.IsHelper(call.Function))
        {
            path.Note(CoreDataNames.IsHelper(call.Function) ? Limits.DecimalsAndText : Limits.Unknown);
            return Fresh(call.Type, "call", path, 0);
        }

        bool changes = call.Arguments.Any(static a => a is CoreRef);
        string key = call.Function + "(" + string.Join(",", values.Select(static v => v.Key)) + ")";
        bool remember = !changes && facts.IsSteady(call.Function);
        if (remember && path.Memo.TryGetValue(key, out Sym? earlier))
        {
            return earlier;
        }

        Sym result = Fresh(call.Type, callee.Name.Replace('.', '_') + "_result", path, 0);
        var after = new List<Sym>(values);
        for (int i = 0; i < call.Arguments.Count; i++)
        {
            if (call.Arguments[i] is CoreRef reference)
            {
                Sym changed = Fresh(reference.Local.Type, reference.Local.Name, path, 0);
                after[i] = changed;
                if (scope is null)
                {
                    path.Locals = path.Locals.SetItem(reference.Local.Index, changed);
                }
                else
                {
                    scope[reference.Local.Index] = changed;
                }
            }
        }

        bool hasRequires = callee.Promises.Any(static p => p.Kind == CorePromiseKind.Requires);
        if (!promise || !hasRequires)
        {
            var given = new List<Sym>(after);
            if (result is not NothingSym)
            {
                given.Add(result);
            }

            foreach (CorePromise ensures in callee.Promises.Where(static p => p.Kind == CorePromiseKind.Ensures))
            {
                path.Assume(Inline(ensures.Helper, given, path));
            }
        }

        if (remember)
        {
            path.Memo = path.Memo.SetItem(key, result);
        }

        return result;
    }

    private Formula Inline(string helperName, List<Sym> arguments, PathState path)
    {
        if (facts.Find(helperName) is not { } helper || arguments.Count > helper.Parameters.Count)
        {
            path.Note(Limits.Unknown);
            return Formula.Name(names.Fresh("p_promise"));
        }

        var scope = new Dictionary<int, Sym>();
        for (int i = 0; i < helper.Parameters.Count; i++)
        {
            CoreLocal parameter = helper.Parameters[i];
            if (i < arguments.Count)
            {
                scope[parameter.Index] = arguments[i];
            }
            else
            {
                path.Note(Limits.Old);
                scope[parameter.Index] = Fresh(parameter.Type, "old", path, 0);
            }
        }

        foreach (CoreStatement statement in helper.Body)
        {
            switch (statement)
            {
                case CoreSet set:
                    scope[set.Local.Index] = Eval(set.Value, scope, path, promise: true);
                    break;
                case CoreJump { Kind: CoreJumpKind.Return, Value: { } value }:
                    return AsFormula(Eval(value, scope, path, promise: true), path);
                default:
                    path.Note(Limits.NestedPromise);
                    return Formula.Name(names.Fresh("p_promise"));
            }
        }

        path.Note(Limits.Unknown);
        return Formula.Name(names.Fresh("p_promise"));
    }
}
