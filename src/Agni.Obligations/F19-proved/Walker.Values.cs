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
        Term unknown = Term.Name(names.Fresh("unknown"));
        names.Limited.TryAdd(unknown.Text, Limits.Unknown);
        return unknown;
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
                    double number => new FloatSym(FloatTerms.Literal(number)),
                    string text when constant.Type.Kind == CoreTypeKind.Text => WrittenText(text, path),
                    _ => Constant(constant.Type, constant.Value),
                };
            case SequenceHasItem:
                return Fresh(CoreType.Bool, "has_item", path, 0);
            case SequenceItem item:
                return FreshReal(item.Type, item.Local.RangeType, item.Local.Name, path);
            case CoreRead read:
                return Read(read.Local, scope, path);
            case CoreRef reference:
                return Read(reference.Local, scope, path);
            case CorePrimitive { Operation: CoreOperation.TaskStart } start:
                return StartTask(start, scope, path, promise);
            case CorePrimitive { Operation: CoreOperation.DeepShare, Arguments: [CoreExpression shared] }:
                return Eval(shared, scope, path, promise);
            case CorePrimitive keeper when IsKeeperOperation(keeper.Operation):
                return Keeper(keeper, scope, path, promise);
            case CorePrimitive primitive:
                return Primitive(primitive, scope, path, promise);
            case CoreInterfaceCall call:
                return InterfaceCall(call, scope, path, promise);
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
                for (int i = 0; i < foreign.Arguments.Count; i++)
                {
                    Sym given = Eval(foreign.Arguments[i], scope, path, promise);
                    if (!promise && given is IntSym number && foreign.Target.LimitsOf(i) is { } limits)
                    {
                        DotNetNumber(foreign, number.Term, limits, path);
                    }
                }

                ForgetAllKeepers(path);
                return Limited(Limits.Foreign, foreign.Type, "dotnet", path);
            case CoreAwait { WaitsForStarted: true } awaited:
                return AwaitStarted(awaited, scope, path, promise);
            case CoreAwait awaited:
                return Eval(awaited.Call, scope, path, promise);
            case CoreDatabaseCall call:
                return DatabaseCall(call, scope, path, promise);
            case CoreDatabaseValue value:
                return DatabaseValue(value, scope, path, promise);
            default:
                return Limited(Limits.Unknown, expression.Type, "unknown", path);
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
                    names.Limited.TryAdd(value.Text, Limits.TooLarge);
                }

                if (!promise && primitive.Operation == CoreOperation.DivideInt)
                {
                    Division(primitive, values, value, path);
                }
                else if (!promise)
                {
                    Overflow(primitive, value, path);
                }
                else if (checking is not null)
                {
                    PromiseArithmetic(primitive, values, value, path);
                }

                return new IntSym(Mode.TwinListLength is not null && Logic.Value(value) is { } fixedValue
                    ? Term.Number(fixedValue) : value);
            }

            case CoreOperation.RemainderInt:
            {
                Term left = AsTerm(values[0], path);
                Term right = AsTerm(values[1], path);
                if (!right.IsNumber)
                {
                    path.Note(Limits.Division);
                }

                if (!promise)
                {
                    DivisorNotZero(primitive, right, path);
                }
                else if (checking is not null)
                {
                    PromiseArithmetic(primitive, values, null, path);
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
                return Bits(primitive, values, path, promise);
            case CoreOperation.ListMake or CoreOperation.ListLength or CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListPush
                or CoreOperation.ListSet or CoreOperation.SetMake or CoreOperation.SetItems or CoreOperation.SetLength or CoreOperation.SetContains
                or CoreOperation.MapMake or CoreOperation.MapLength or CoreOperation.MapGet or CoreOperation.MapSet or CoreOperation.MapContains:
                if ((FloatList(primitive, values, path, promise) ?? Collection(primitive, values, path, promise)) is { } known)
                {
                    return known;
                }

                UnknownListGuard(primitive, values, path, promise);

                return Limited(CollectionLimit(primitive.Operation is CoreOperation.ListMake or CoreOperation.SetMake or CoreOperation.MapMake || primitive.Arguments.Count == 0 ? primitive.Type : primitive.Arguments[0].Type), primitive.Type, "collection", path);
            case CoreOperation.MapKeys or CoreOperation.MapValue:
                return Limited(Limits.Maps, primitive.Type, "collection", path);
            case CoreOperation.SetAdd or CoreOperation.SetRemove:
                return Limited(Limits.SetChanged, primitive.Type, "set", path);
            case CoreOperation.ListTryGet:
                return Limited(Limits.ListLookup, primitive.Type, "found", path);
            case CoreOperation.CaptureMake or CoreOperation.CaptureGet:
                return Limited(Limits.Captured, primitive.Type, "captured", path);
            case CoreOperation.Print:
                return NothingSym.Value;
            case CoreOperation.CompareText:
                return CompareTexts(values, path);
            case CoreOperation.TextLength or CoreOperation.TextPart or CoreOperation.TextAt
                or CoreOperation.TextContains or CoreOperation.TextStartsWith or CoreOperation.TextEndsWith:
                return TextLibrary(primitive, values, path, promise);
            case CoreOperation.TextTrim or CoreOperation.TextToUpper or CoreOperation.TextToLower or CoreOperation.TextFind
                or CoreOperation.TextSplit or CoreOperation.TextLines or CoreOperation.TextReplace or CoreOperation.TextJoin
                or CoreOperation.TextToInt or CoreOperation.TextToFloat:
                return TextFunction(primitive, values, path, promise);
            case CoreOperation.CallValue:
                ForgetAllKeepers(path);
                return Limited(Limits.FunctionValue, primitive.Type, "value", path);
            case CoreOperation.AddFloat or CoreOperation.SubtractFloat or CoreOperation.MultiplyFloat or CoreOperation.DivideFloat
                or CoreOperation.RemainderFloat or CoreOperation.NegateFloat or CoreOperation.IntToFloat or CoreOperation.RoundToInt:
                return Floats(primitive, values, path, promise);
            case CoreOperation.FloatIsNaN or CoreOperation.FloatIsFinite:
                return FloatClass(primitive, values, path);
            case CoreOperation.TextOf or CoreOperation.Concat or CoreOperation.QuoteText:
                return TextValue(primitive, values, path);
            case CoreOperation.Less or CoreOperation.LessEqual or CoreOperation.Greater or CoreOperation.GreaterEqual
                when operand is CoreTypeKind.FloatType:
                return FloatOrder(primitive, values, path);
            case CoreOperation.Less or CoreOperation.LessEqual or CoreOperation.Greater or CoreOperation.GreaterEqual
                when operand is CoreTypeKind.Text:
                return Limited(Limits.DecimalsAndText, primitive.Type, "value", path);
            case CoreOperation.ListSort:
                return Limited(Limits.Sorted, primitive.Type, "sorted", path);
            case CoreOperation.ListIsSorted or CoreOperation.ListSameItemsGeneric:
                return Limited(Limits.GenericProperty, primitive.Type, "value", path);
            default:
                return Limited(Limits.Unknown, primitive.Type, "value", path);
        }
    }

    private Sym Limited(string limit, CoreType type, string hint, PathState path)
    {
        path.Note(limit);
        Sym made = Fresh(type, hint, path, 0);
        if (made is IntSym { Term.Kind: TermKind.Name } number)
        {
            names.Limited.TryAdd(number.Term.Text, limit);
        }
        else if (made is FloatSym { Pattern.Kind: TermKind.Name } pattern)
        {
            names.Limited.TryAdd(pattern.Pattern.Text, limit);
        }

        return made;
    }

    private string? LimitOf(IEnumerable<Term> terms, PathState path, bool division)
    {
        var parts = terms.SelectMany(Logic.SubTerms).ToList();
        bool product = parts.Any(Logic.IsProduct);
        foreach (Term part in parts)
        {
            if (part.Kind == TermKind.Name && names.Limited.TryGetValue(part.Text, out string? limit))
            {
                return limit;
            }

            if ((BitLimit(part) ?? TextLimit(part)) is { } bits)
            {
                return bits;
            }

            if (FloatLimit(part) is { } floats)
            {
                return floats;
            }

            if (!product && division && part.Kind is TermKind.Divide or TermKind.Remainder && !part.Args[1].IsNumber)
            {
                return Limits.Division;
            }
        }

        if (product)
        {
            return Limits.NonLinear;
        }

        return path.Limits.FirstOrDefault(l => !Limits.IsValueLimit(l) && (l is not Limits.Loop || FromLoop(parts.Where(static t => t.Kind == TermKind.Name).Select(static t => t.Text), path)));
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

    private Formula Same(Sym left, Sym right, PathState path, bool identity = false, bool twins = false)
    {
        switch (left, right)
        {
            case (IntSym a, IntSym b):
                return Formula.Equal(a.Term, b.Term);
            case (FloatSym a, FloatSym b):
                return twins ? FloatTerms.SameAnswer(a.Pattern, b.Pattern)
                    : identity ? Formula.Equal(a.Pattern, b.Pattern) : FloatTerms.Compare(CoreOperation.Equal, a.Pattern, b.Pattern);
            case (BoolSym a, BoolSym b):
                return Formula.Same(a.Formula, b.Formula);
            case (NothingSym, NothingSym):
                return Formula.True;
            case (TextSym a, TextSym b):
                return SameText(a, b, path);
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
                        fields.Add(Same(a.Fields[c][f], b.Fields[c][f], path, identity, twins));
                    }

                    Formula all = Formula.AllOf(fields);
                    parts.Add(a.Type.IsChoice ? Formula.IfThen(Formula.Equal(a.Tag, Term.Number(c)), all) : all);
                }

                return Formula.AllOf(parts);
            }

            case (OpaqueSym a, OpaqueSym b) when a.Id == b.Id && (twins || !ProgramFacts.MayHoldFloat(program, a.Type)):
                return Formula.True;
            case (ListSym or SetSym, ListSym or SetSym) when string.Equals(left.Key, right.Key, StringComparison.Ordinal)
                && (twins || !ProgramFacts.MayHoldFloat(program, ElementOf(left))):
                return Formula.True;
            default:
                path.Note(left switch
                {
                    OpaqueSym { Type.Kind: CoreTypeKind.List or CoreTypeKind.Map } opaque => CollectionLimit(opaque.Type),
                    _ when EqualityUsesDecimalOrText(left) || EqualityUsesDecimalOrText(right) => Limits.DecimalsAndText,
                    _ => Limits.Unknown,
                });
                string fact = names.Fresh("p_same");
                if (left is OpaqueSym { InputEqualities: { } leftEqualities } && right is OpaqueSym { TextLiteral: { } rightLiteral })
                {
                    leftEqualities.Add(new TextEquality(fact, rightLiteral));
                }
                else if (right is OpaqueSym { InputEqualities: { } rightEqualities } && left is OpaqueSym { TextLiteral: { } leftLiteral })
                {
                    rightEqualities.Add(new TextEquality(fact, leftLiteral));
                }

                return Formula.Name(fact);
        }
    }

    private bool EqualityUsesDecimalOrText(Sym value) => value switch
    {
        FloatSym or TextSym => true,
        OpaqueSym opaque => HasDecimalOrText(opaque.Type, []),
        DataSym data => data.Fields.Any(fields => fields.Any(EqualityUsesDecimalOrText)),
        ListSym or SetSym => HasDecimalOrText(ElementOf(value), []),
        _ => false,
    };

    private bool HasDecimalOrText(CoreType type, HashSet<string> seen) =>
        type.Kind is CoreTypeKind.FloatType or CoreTypeKind.Text
        || (type.IsData || type.Kind is CoreTypeKind.List or CoreTypeKind.Set)
            && type.Arguments.Any(argument => HasDecimalOrText(argument, seen))
        || type.IsData && seen.Add(type.Name) && program.FindDataType(type.Name) is { } data
            && data.Cases.Any(item => item.Fields.Any(field => HasDecimalOrText(field.Type, seen)));

    private static CoreType ElementOf(Sym collection) => collection switch
    {
        ListSym list => list.Element,
        SetSym set => set.Items.Element,
        _ => CoreType.FloatType,
    };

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
        int known = guards?.Count ?? 0;
        path.Facts = saved.Add(condition);
        Sym value = Eval(expression, scope, path, promise);
        var added = path.Facts.Skip(saved.Count + 1).ToList();
        path.Facts = saved;
        path.Assume(Formula.IfThen(condition, Formula.AllOf(added)));
        WrapGuards(condition, known);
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

            case (FloatSym a, FloatSym b):
            {
                if (a.Pattern.Equals(b.Pattern))
                {
                    return a;
                }

                Term merged = Term.Name(names.Fresh("pick"));
                path.Assume(Formula.IfThen(condition, Formula.Equal(merged, a.Pattern)));
                path.Assume(Formula.IfThen(Formula.Negate(condition), Formula.Equal(merged, b.Pattern)));
                return new FloatSym(merged);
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
            case (KeeperSym a, KeeperSym b) when a.Id == b.Id:
                return a;
            case (TextSym a, TextSym b):
                return MergeText(condition, a, b, path);
            case (ListSym or SetSym, ListSym or SetSym) when string.Equals(whenTrue.Key, whenFalse.Key, StringComparison.Ordinal):
                return whenTrue;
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

        if (CoreNamedProperties.PropertyOf(call.Function) is { } property)
        {
            return (Sym?)NamedProperty(property, values, path) ?? Fresh(CoreType.Bool, "property", path, 0);
        }

        if (call.Function.StartsWith(CoreDataNames.EqualsPrefix, StringComparison.Ordinal) && values.Count == 2)
        {
            return new BoolSym(Same(values[0], values[1], path));
        }

        if (call.Function.StartsWith(CoreCollectionNames.ContainsPrefix, StringComparison.Ordinal)
            && values is [ListSym { HasCodes: true } list, Sym item] && ItemTerm(item) is { } code)
        {
            return new BoolSym(Has(list, code));
        }

        if (!promise && function.Decreases is { } shrinking && string.Equals(call.Function, function.Name, StringComparison.Ordinal))
        {
            CallsItself(shrinking, call, values, path);
        }
        else if (!promise && function.Decreases is { } mine && facts.Find(call.Function) is { Decreases: { } theirs }
            && facts.InCircle(function.Name, call.Function))
        {
            CallsInCircle(mine, theirs, call, values, path);
        }

        if (call.Function.StartsWith(CoreJson.Prefix, StringComparison.Ordinal))
        {
            return JsonResult(call, values, path, promise);
        }

        if (facts.Find(call.Function) is not { } callee || CoreDataNames.IsHelper(call.Function))
        {
            return Limited(call.Function.StartsWith(CoreDataNames.TextPrefix, StringComparison.Ordinal) ? Limits.DecimalsAndText : Limits.Unknown, call.Type, "call", path);
        }

        if (RuleCall(call, callee, values, path) is { } looked)
        {
            return looked;
        }

        bool proving = Proving(path);
        if (proving && callee.IsLemma && !promise)
        {
            LemmaArguments(call, callee, values, path);
        }

        bool changes = call.Arguments.Any(static a => a is CoreRef);
        string key = CallKey(call.Function, values);
        bool remember = !changes && facts.IsSteady(call.Function);
        if (remember && path.Memo.TryGetValue(key, out Sym? earlier))
        {
            return earlier;
        }

        bool neverRuns = (proving || measuring is not null) && !callee.IsLemma;
        Formula fits = neverRuns ? InputsFit(values, path) : Formula.True;
        bool noted = promisedInCheck is not null && callee.ReturnRange is not null && callee.Library is null;
        Sym result = promise || proving || (noted && ignoresPromises)
            ? Fresh(call.Type, callee.Name.Replace('.', '_') + "_result", path, 0)
            : FreshReal(call.Type, callee.ReturnRange, callee.Name.Replace('.', '_') + "_result", path);
        if (!promise && !proving)
        {
            Produced(result, (program.ShownName(callee.Name), callee.Library is not null));
        }

        if (proving && !promise && callee.ReturnRange is { } returned && !callee.IsLemma)
        {
            AssumeRange(returned, result, fits, path);
            Trust(callee, path);
        }
        List<Sym> after = AfterCall(call.Arguments, values, scope, path, callee.Parameters);
        IReadOnlyList<CorePromise> inherited = callee.Library is { } provider
            ? [.. callee.InheritedPromises.Where(p => p.Kind != CorePromiseKind.Ensures || provider.ProvedEnsures.Contains(p.Text, StringComparer.Ordinal))]
            : callee.InheritedPromises;
        bool ignored = false;
        if (promisedInCheck is not null && (noted || callee.Promises.Concat(inherited).Any(static p => p.Kind == CorePromiseKind.Ensures)))
        {
            promisedInCheck.Add(callee.Name);
            ignored = ignoresPromises;
        }

        if (inherited.Count > 0 && !ignored)
        {
            AssumeInterfaceEnsures(inherited, values, after, result, path, promise, callee, fits);
        }

        bool hasRequires = callee.Promises.Any(static p => p.Kind == CorePromiseKind.Requires);
        Formula allowed = promise || neverRuns ? Formula.Both(fits, InheritedRequirements(callee, values, path)) : fits;
        List<Sym>? olds = !promise || !hasRequires ? OldValues(callee, values, path) : null;
        KeepersAfterCall(callee, path);
        if (!ignored && (!promise || !hasRequires))
        {
            var given = new List<Sym>(after);
            if (result is not NothingSym)
            {
                given.Add(result);
            }

            if (olds is not null)
            {
                given.AddRange(olds);
            }

            PromiseSite? outer = checking;
            checking = null;
            foreach (CorePromise ensures in callee.Promises.Where(static p => p.Kind == CorePromiseKind.Ensures))
            {
                if (callee.Library is { } imported && !imported.ProvedEnsures.Contains(ensures.Text, StringComparer.Ordinal))
                {
                    continue;
                }

                path.Assume(Formula.IfThen(allowed, Inline(ensures.Helper, given, path)));
                if (proving || measuring is not null)
                {
                    Trust(callee, path);
                }
            }

            checking = outer;
        }

        CutInterfaceCircle(call);
        if (neverRuns)
        {
            MadeInProof(result, callee, values, fits);
        }

        FollowRecursion(callee, values, result, changes, fits, path);
        Unfold(callee, values, result, changes, fits, path);
        if (remember)
        {
            path.Memo = path.Memo.SetItem(key, result);
        }

        return result;
    }
}
