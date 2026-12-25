using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed class EntryChecks
{
    private readonly Dictionary<string, string> _helpers = new(StringComparer.Ordinal);
    private readonly List<CoreFunction> _into;

    private readonly CoreNames _names;

    public EntryChecks(List<CoreFunction> into, CoreNames names)
    {
        _into = into;
        _names = names;
    }

    public static bool HoldsRange(AgniType type) => Holds(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));

    public static IReadOnlyList<RangeTypeSymbol> RangesIn(AgniType type)
    {
        var found = new List<RangeTypeSymbol>();
        Collect(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), found, []);
        return found;
    }

    public static IReadOnlyList<AgniType> CheckedTextsIn(AgniType type)
    {
        var found = new List<AgniType>();
        Collect(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), [], found);
        return [.. found.Distinct()];
    }

    public string HelperFor(AgniType type)
    {
        string key = CoreBuiltInData.KeyOf(type, _names);
        if (_helpers.TryGetValue(key, out string? name))
        {
            return name;
        }

        name = CoreDataNames.FitsPrefix + key;
        _helpers.Add(key, name);
        _into.Add(Build(type, name));
        return name;
    }

    public string? FieldPathHelper(AgniType type, RangeTypeSymbol rule, bool isReceiver)
    {
        AgniType? recordType = type.Kind == TypeKind.List ? type.Element : isReceiver ? type : null;
        if (recordType is not { Kind: TypeKind.Record, Data: { } record }
            || !IsSimpleBound(rule.Rule)
            || !record.Cases[0].Fields.Any(field => field.Type.Range?.Descends(rule) == true))
        {
            return null;
        }

        string key = "$fieldPath$" + CoreBuiltInData.KeyOf(type, _names) + "$" + _names.Rule(rule);
        if (!_helpers.TryGetValue(key, out string? name))
        {
            name = CoreDataNames.FitsPrefix + key;
            _helpers.Add(key, name);
            _into.Add(type.Kind == TypeKind.List
                ? BuildListFieldPath(type, record.Cases[0], rule, name)
                : BuildRecordFieldPath(type, record.Cases[0], rule, name));
        }

        return name;
    }

    private static bool IsSimpleBound(SyntaxNode node)
    {
        if (node.Kind == SyntaxKind.ParenthesizedExpression)
        {
            return IsSimpleBound(node.ChildNodes().First());
        }

        if (node.Kind != SyntaxKind.BinaryExpression)
        {
            return false;
        }

        var binary = new BinarySyntax(node);
        return binary.Operator.Kind switch
        {
            TokenKind.AndKeyword or TokenKind.OrKeyword => IsSimpleBound(binary.Left) && IsSimpleBound(binary.Right),
            TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual
                or TokenKind.EqualEqual or TokenKind.BangEqual =>
                (IsValue(binary.Left) && IsBoundLiteral(binary.Right)) || (IsValue(binary.Right) && IsBoundLiteral(binary.Left)),
            _ => false,
        };
    }

    private static bool IsValue(SyntaxNode node) =>
        node.Kind == SyntaxKind.NameExpression && node.FirstToken.Kind == TokenKind.ValueKeyword;

    private static bool IsBoundLiteral(SyntaxNode node)
    {
        if (node.Kind == SyntaxKind.UnaryExpression && new UnarySyntax(node) is { Operator.Kind: TokenKind.Minus } negative)
        {
            node = negative.Operand;
        }

        return node.Kind == SyntaxKind.LiteralExpression && node.FirstToken.Kind is TokenKind.IntegerLiteral or TokenKind.FloatLiteral;
    }

    private CoreFunction BuildListFieldPath(AgniType type, CaseSymbol record, RangeTypeSymbol rule, string name)
    {
        TextSpan at = default;
        CoreType list = _names.TypeOf(type);
        var items = new CoreLocal(0, "items", list, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(1, "index", CoreType.IntType, CoreLocalKind.Temporary, at);
        var item = new CoreLocal(2, "item", list.Arguments[0], CoreLocalKind.Temporary, at);
        var readIndex = new CoreRead(index, at);
        var readItems = new CoreRead(items, at);
        var length = new CorePrimitive(CoreOperation.ListLength, [readItems], CoreType.IntType, at);
        var visit = new List<CoreStatement>
        {
            new CoreSet(item, new CorePrimitive(CoreOperation.ListGet, [readItems, readIndex], item.Type, at), at),
        };

        visit.AddRange(FieldPaths(item, record, rule, readIndex));
        visit.Add(new CoreSet(index, Plus(index), at));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, [items], CoreType.Text, [items, index, item],
            [
                new CoreSet(index, Number(0), at),
                new CoreLoop(0, [], new CorePrimitive(CoreOperation.Less, [readIndex, length], CoreType.Bool, at), visit, [], at),
                new CoreJump(CoreJumpKind.Return, null, Fine(at), at),
            ], at, at)
        {
            TypeParameters = CoreLowering.ParametersIn(list),
        };
    }

    private CoreFunction BuildRecordFieldPath(AgniType type, CaseSymbol record, RangeTypeSymbol rule, string name)
    {
        TextSpan at = default;
        var item = new CoreLocal(0, "item", _names.TypeOf(type), CoreLocalKind.Parameter, at);
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, [item], CoreType.Text, [item],
            [.. FieldPaths(item, record, rule, null), new CoreJump(CoreJumpKind.Return, null, Fine(at), at)], at, at)
        {
            TypeParameters = CoreLowering.ParametersIn(item.Type),
        };
    }

    private IEnumerable<CoreStatement> FieldPaths(CoreLocal item, CaseSymbol record, RangeTypeSymbol rule, CoreRead? index)
    {
        TextSpan at = default;
        foreach (FieldSymbol field in record.Fields)
        {
            if (field.Type.Range is not { } range || !range.Descends(rule))
            {
                continue;
            }

            var value = new CoreGetField(new CoreRead(item, at), record.Name, field.Index, _names.TypeOf(field.Type), at);
            CoreExpression path = index is null
                ? new CoreConstant(CoreType.Text, "." + field.Name, at)
                : new CorePrimitive(CoreOperation.Concat,
                    [new CoreConstant(CoreType.Text, "[", at), new CorePrimitive(CoreOperation.TextOf, [index], CoreType.Text, at),
                        new CoreConstant(CoreType.Text, "]." + field.Name, at)], CoreType.Text, at);
            var fits = new CoreCall(_names.Rule(rule), [value], CoreType.Bool, at);
            yield return new CoreIf(fits, [], [new CoreJump(CoreJumpKind.Return, null, path, at)], at);
        }
    }

    private static bool Holds(AgniType type, HashSet<AgniType> seen) => type.Kind switch
    {
        TypeKind.Range or TypeKind.CheckedText => true,
        TypeKind.Option or TypeKind.List or TypeKind.Set => Holds(type.Element!, seen),
        TypeKind.Result => Holds(type.Element!, seen) || Holds(type.Failure!, seen),
        TypeKind.Map => Holds(type.Key!, seen) || Holds(type.Element!, seen),
        TypeKind.Record or TypeKind.Choice when type.Data is { } data =>
            !data.Definition.IsKeeper && seen.Add(type) && data.Cases.SelectMany(static c => c.Fields).Any(f => Holds(f.Type, seen)),
        _ => false,
    };

    private static void Collect(AgniType type, HashSet<AgniType> seen, List<RangeTypeSymbol> found, List<AgniType> texts)
    {
        switch (type.Kind)
        {
            case TypeKind.Range when type.Range is { } range:
                foreach (RangeTypeSymbol step in range.Chain.Where(s => !found.Contains(s)))
                {
                    found.Add(step);
                }

                break;
            case TypeKind.CheckedText:
                texts.Add(type);
                break;
            case TypeKind.Option or TypeKind.List or TypeKind.Set:
                Collect(type.Element!, seen, found, texts);
                break;
            case TypeKind.Result:
                Collect(type.Element!, seen, found, texts);
                Collect(type.Failure!, seen, found, texts);
                break;
            case TypeKind.Map:
                Collect(type.Key!, seen, found, texts);
                Collect(type.Element!, seen, found, texts);
                break;
            case TypeKind.Record or TypeKind.Choice when type.Data is { } data && !data.Definition.IsKeeper && seen.Add(type):
                foreach (FieldSymbol field in data.Cases.SelectMany(static c => c.Fields))
                {
                    Collect(field.Type, seen, found, texts);
                }

                break;
            default:
                break;
        }
    }

    private CoreFunction Build(AgniType type, string name)
    {
        TextSpan at = default;
        var value = new CoreLocal(0, "value", _names.TypeOf(type), CoreLocalKind.Parameter, at);
        var walk = new Walk([value], _names);
        var pushes = new List<CoreStatement>();
        walk.Push(type, new CoreRead(value, at), pushes);
        var branches = new List<(CoreLocal Stack, CoreLocal Top, List<CoreStatement> Work)>();
        for (int i = 0; i < walk.Kinds.Count; i++)
        {
            (AgniType kind, CoreLocal stack, CoreLocal top) = walk.Kinds[i];
            CoreLocal item = walk.Add("item", _names.TypeOf(kind));
            var work = new List<CoreStatement>
            {
                new CoreSet(top, Minus(top), at),
                new CoreSet(item, new CorePrimitive(CoreOperation.ListGet, [new CoreRead(stack, at), new CoreRead(top, at)], item.Type, at), at),
            };
            walk.Process(kind, item, work);
            branches.Add((stack, top, work));
        }

        CoreLocal picked = walk.Add("kind", CoreType.IntType);
        IReadOnlyList<CoreStatement> dispatch = [];
        for (int i = branches.Count - 1; i >= 0; i--)
        {
            dispatch =
            [
                new CoreIf(
                    new CorePrimitive(CoreOperation.Equal, [new CoreRead(picked, at), Number(i)], CoreType.Bool, at),
                    branches[i].Work,
                    dispatch,
                    at),
            ];
        }

        var body = new List<CoreStatement>
        {
            new CoreSet(walk.Order, Empty(walk.Order.Type), at),
            new CoreSet(walk.OrderTop, Number(0), at),
        };
        foreach ((AgniType _, CoreLocal stack, CoreLocal top) in walk.Kinds)
        {
            body.Add(new CoreSet(stack, Empty(stack.Type), at));
            body.Add(new CoreSet(top, Number(0), at));
        }

        body.AddRange(pushes);
        body.Add(new CoreLoop(
            walk.NextLoop(),
            [],
            new CorePrimitive(CoreOperation.Greater, [new CoreRead(walk.OrderTop, at), Number(0)], CoreType.Bool, at),
            [
                new CoreSet(walk.OrderTop, Minus(walk.OrderTop), at),
                new CoreSet(picked, new CorePrimitive(CoreOperation.ListGet, [new CoreRead(walk.Order, at), new CoreRead(walk.OrderTop, at)], CoreType.IntType, at), at),
                .. dispatch,
            ],
            [],
            at));
        body.Add(new CoreJump(CoreJumpKind.Return, null, Fine(at), at));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, [value], CoreType.Text, walk.Locals, body, at, at) { TypeParameters = CoreLowering.ParametersIn(value.Type) };
    }

    private static CoreConstant Number(long value) => new(CoreType.IntType, value, default);

    private static CorePrimitive Empty(CoreType list) => new(CoreOperation.ListMake, [], list, default);

    private static CorePrimitive Minus(CoreLocal counter) =>
        new(CoreOperation.SubtractInt, [new CoreRead(counter, default), Number(1)], CoreType.IntType, default);

    private static CorePrimitive Plus(CoreLocal counter) =>
        new(CoreOperation.AddInt, [new CoreRead(counter, default), Number(1)], CoreType.IntType, default);

    private static CoreConstant Fine(TextSpan at) => new(CoreType.Text, string.Empty, at);

    private sealed class Walk
    {
        private readonly Dictionary<string, int> _kindOf = new(StringComparer.Ordinal);
        private int _loops;

        private readonly CoreNames _names;

        public Walk(List<CoreLocal> locals, CoreNames names)
        {
            Locals = locals;
            _names = names;
            Order = Add("kinds", CoreType.ListOf(CoreType.IntType));
            OrderTop = Add("top", CoreType.IntType);
        }

        public List<CoreLocal> Locals { get; }


        public List<(AgniType Type, CoreLocal Stack, CoreLocal Top)> Kinds { get; } = [];

        public CoreLocal Order { get; }

        public CoreLocal OrderTop { get; }

        public int NextLoop() => _loops++;

        public CoreLocal Add(string name, CoreType type)
        {
            var local = new CoreLocal(Locals.Count, "$w" + Locals.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "$" + name, type, CoreLocalKind.Temporary, default);
            Locals.Add(local);
            return local;
        }

        public void Push(AgniType type, CoreExpression value, List<CoreStatement> into)
        {
            TextSpan at = default;
            if (!HoldsRange(type))
            {
                return;
            }

            CoreLocal held = Add("held", _names.TypeOf(type));
            into.Add(new CoreSet(held, value, at));
            switch (type.Kind)
            {
                case TypeKind.Option:
                {
                    var inside = new List<CoreStatement>();
                    Push(type.Element!, new CoreGetField(new CoreRead(held, at), BuiltInTypes.Some, 0, _names.TypeOf(type.Element!), at), inside);
                    into.Add(new CoreIf(new CoreIsCase(new CoreRead(held, at), BuiltInTypes.Some, at), inside, [], at));
                    break;
                }

                case TypeKind.Result:
                {
                    var ok = new List<CoreStatement>();
                    if (type.Element!.Kind != TypeKind.Nothing)
                    {
                        Push(type.Element!, new CoreGetField(new CoreRead(held, at), BuiltInTypes.Ok, 0, _names.TypeOf(type.Element!), at), ok);
                    }

                    var err = new List<CoreStatement>();
                    Push(type.Failure!, new CoreGetField(new CoreRead(held, at), BuiltInTypes.Err, 0, _names.TypeOf(type.Failure!), at), err);
                    into.Add(new CoreIf(new CoreIsCase(new CoreRead(held, at), BuiltInTypes.Ok, at), ok, err, at));
                    break;
                }

                default:
                {
                    int kind = KindFor(type);
                    (AgniType _, CoreLocal stack, CoreLocal top) = Kinds[kind];
                    var pushed = new List<CoreStatement>();
                    Append(Order, OrderTop, Number(kind), pushed);
                    Append(stack, top, new CoreRead(held, at), pushed);
                    if (type.Kind is TypeKind.Record or TypeKind.Choice or TypeKind.List or TypeKind.Set or TypeKind.Map)
                    {
                        into.Add(new CoreIf(new CorePrimitive(CoreOperation.FirstVisit, [Number(kind), new CoreRead(held, at)], CoreType.Bool, at), pushed, [], at));
                    }
                    else
                    {
                        into.AddRange(pushed);
                    }

                    break;
                }
            }
        }

        public void Process(AgniType type, CoreLocal item, List<CoreStatement> into)
        {
            TextSpan at = default;
            switch (type.Kind)
            {
                case TypeKind.Range when type.Range is { } range:
                    foreach (RangeTypeSymbol step in range.Chain)
                    {
                        into.Add(new CoreIf(
                            new CorePrimitive(CoreOperation.Not, [new CoreCall(_names.Rule(step), [new CoreRead(item, at)], CoreType.Bool, at)], CoreType.Bool, at),
                            [new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Text, _names.Qualify(step, step.Name), at), at)],
                            [],
                            at));
                    }

                    break;
                case TypeKind.CheckedText:
                    into.Add(new CoreIf(
                        WebValueLowering.Fits(new CoreRead(item, at), type, at),
                        [],
                        [new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Text, _names.Range(type)!, at), at)],
                        at));
                    break;
                case TypeKind.Record or TypeKind.Choice when type.Data is { } data:
                    foreach (CaseSymbol made in data.Cases)
                    {
                        var fields = new List<CoreStatement>();
                        for (int i = made.Fields.Count - 1; i >= 0; i--)
                        {
                            FieldSymbol field = made.Fields[i];
                            Push(field.Type, new CoreGetField(new CoreRead(item, at), made.Name, field.Index, _names.TypeOf(field.Type), at), fields);
                        }

                        if (fields.Count > 0 && data.IsChoice)
                        {
                            into.Add(new CoreIf(new CoreIsCase(new CoreRead(item, at), made.Name, at), fields, [], at));
                        }
                        else
                        {
                            into.AddRange(fields);
                        }
                    }

                    break;
                case TypeKind.List or TypeKind.Set or TypeKind.Map:
                {
                    AgniType walked = type.Kind == TypeKind.Map ? type.Key! : type.Element!;
                    CoreType listType = type.Kind == TypeKind.List ? item.Type : CoreType.ListOf(_names.TypeOf(walked));
                    CoreExpression items = type.Kind switch
                    {
                        TypeKind.Map => new CorePrimitive(CoreOperation.MapKeys, [new CoreRead(item, at)], listType, at),
                        TypeKind.Set => new CorePrimitive(CoreOperation.SetItems, [new CoreRead(item, at)], listType, at),
                        _ => new CoreRead(item, at),
                    };
                    CoreLocal list = Add("items", listType);
                    CoreLocal index = Add("index", CoreType.IntType);
                    CoreLocal current = Add("current", listType.Arguments[0]);
                    var each = new List<CoreStatement>
                    {
                        new CoreSet(current, new CorePrimitive(CoreOperation.ListGet, [new CoreRead(list, at), new CoreRead(index, at)], listType.Arguments[0], at), at),
                    };
                    if (type.Kind == TypeKind.Map)
                    {
                        var found = new CorePrimitive(CoreOperation.MapGet, [new CoreRead(item, at), new CoreRead(current, at)], CoreBuiltInData.OptionOf(type.Element!, _names), at);
                        Push(type.Element!, new CoreGetField(found, BuiltInTypes.Some, 0, _names.TypeOf(type.Element!), at), each);
                    }

                    Push(walked, new CoreRead(current, at), each);
                    each.Add(new CoreSet(index, Minus(index), at));
                    into.Add(new CoreSet(list, items, at));
                    into.Add(new CoreSet(index, LastIndex(list, at), at));
                    into.Add(new CoreLoop(
                        NextLoop(),
                        [],
                        new CorePrimitive(CoreOperation.GreaterEqual, [new CoreRead(index, at), Number(0)], CoreType.Bool, at),
                        each,
                        [],
                        at));
                    break;
                }

                default:
                    throw new InvalidOperationException("The entry check cannot walk the type " + type.Name + ".");
            }
        }

        private static CorePrimitive LastIndex(CoreLocal list, TextSpan at) =>
            new(CoreOperation.SubtractInt, [new CorePrimitive(CoreOperation.ListLength, [new CoreRead(list, at)], CoreType.IntType, at), Number(1)], CoreType.IntType, at);

        private int KindFor(AgniType type)
        {
            string key = CoreBuiltInData.KeyOf(type, _names);
            if (_kindOf.TryGetValue(key, out int kind))
            {
                return kind;
            }

            kind = Kinds.Count;
            _kindOf.Add(key, kind);
            CoreLocal stack = Add("stack", CoreType.ListOf(_names.TypeOf(type)));
            CoreLocal top = Add("top", CoreType.IntType);
            Kinds.Add((type, stack, top));
            return kind;
        }

        private static void Append(CoreLocal stack, CoreLocal top, CoreExpression value, List<CoreStatement> into)
        {
            TextSpan at = default;
            into.Add(new CoreIf(
                new CorePrimitive(CoreOperation.Less, [new CoreRead(top, at), new CorePrimitive(CoreOperation.ListLength, [new CoreRead(stack, at)], CoreType.IntType, at)], CoreType.Bool, at),
                [new CoreSet(stack, new CorePrimitive(CoreOperation.ListSet, [new CoreRead(stack, at), new CoreRead(top, at), value], stack.Type, at), at)],
                [new CoreSet(stack, new CorePrimitive(CoreOperation.ListPush, [new CoreRead(stack, at), value], stack.Type, at), at)],
                at));
            into.Add(new CoreSet(top, Plus(top), at));
        }
    }
}
