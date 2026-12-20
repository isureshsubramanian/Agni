using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreLowering
{
    internal static CoreExpression Same(CoreType type, CoreExpression left, CoreExpression right, TextSpan at) =>
        type.IsData || type.IsComposite
            ? new CoreCall(CoreDataNames.EqualsFunction(type.Name), [left, right], CoreType.Bool, at) { TypeArguments = ParametersIn(type) }
            : new CorePrimitive(CoreOperation.Equal, [left, right], CoreType.Bool, at);

    internal static CoreExpression ItemText(CoreType type, CoreExpression value, TextSpan at) => type.Kind switch
    {
        CoreTypeKind.Text => new CorePrimitive(CoreOperation.QuoteText, [value], CoreType.Text, at),
        CoreTypeKind.Record or CoreTypeKind.Choice or CoreTypeKind.List or CoreTypeKind.Map or CoreTypeKind.Set =>
            new CoreCall(CoreDataNames.TextFunction(type.Name), [value], CoreType.Text, at) { TypeArguments = ParametersIn(type) },
        _ => new CorePrimitive(CoreOperation.TextOf, [value], CoreType.Text, at),
    };

    private static List<CoreFunction> CompositeHelpers(CheckedFile file, IReadOnlyDictionary<string, CoreDataType> types, CoreNames names)
    {
        var made = new SortedDictionary<string, CoreFunction>(StringComparer.Ordinal);
        foreach (AgniType used in file.TypesInUse())
        {
            if (used.Kind is not (TypeKind.List or TypeKind.Map or TypeKind.Set))
            {
                continue;
            }

            CoreType type = names.TypeOf(used);
            CoreType? option = used.Kind == TypeKind.Map ? CoreBuiltInData.OptionOf(used.Element!, names) : null;
            if (!CoreCollectionNames.CannotCompare(type, types))
            {
                made.TryAdd(CoreDataNames.EqualsFunction(type.Name), EqualsOf(type, option));
            }

            if (!CoreCollectionNames.CannotPrint(type, types))
            {
                made.TryAdd(CoreDataNames.TextFunction(type.Name), TextOf(type, option));
            }
        }

        return [.. made.Values];
    }

    private static CoreFunction EqualsOf(CoreType type, CoreType? found)
    {
        TextSpan at = default;
        var left = new CoreLocal(0, "left", type, CoreLocalKind.Parameter, at);
        var right = new CoreLocal(1, "right", type, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(2, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(3, "count", CoreType.IntType, CoreLocalKind.Var, at);
        CoreType walked = type.Kind == CoreTypeKind.List ? type : CoreType.ListOf(type.Arguments[0]);
        var items = new CoreLocal(4, "items", type.Kind == CoreTypeKind.List ? CoreType.IntType : walked, CoreLocalKind.Var, at);
        CoreOperation length = type.Kind switch
        {
            CoreTypeKind.Map => CoreOperation.MapLength,
            CoreTypeKind.Set => CoreOperation.SetLength,
            _ => CoreOperation.ListLength,
        };
        CoreExpression itemsOf = type.Kind switch
        {
            CoreTypeKind.Map => new CorePrimitive(CoreOperation.MapKeys, [new CoreRead(left, at)], walked, at),
            CoreTypeKind.Set => new CorePrimitive(CoreOperation.SetItems, [new CoreRead(left, at)], walked, at),
            _ => new CoreConstant(CoreType.IntType, 0L, at),
        };
        CoreExpression source = type.Kind == CoreTypeKind.List ? new CoreRead(left, at) : new CoreRead(items, at);
        var current = new CorePrimitive(CoreOperation.ListGet, [source, new CoreRead(index, at)], walked.Arguments[0], at);
        CoreExpression same;
        switch (type.Kind)
        {
            case CoreTypeKind.Map:
                CoreType value = type.Arguments[1];
                CoreType option = found ?? CoreBuiltInData.OptionType(value);
                CoreExpression mine = new CoreGetField(new CorePrimitive(CoreOperation.MapGet, [new CoreRead(left, at), current], option, at), BuiltInTypes.Some, 0, value, at);
                CoreExpression theirs = new CoreGetField(new CorePrimitive(CoreOperation.MapGet, [new CoreRead(right, at), current], option, at), BuiltInTypes.Some, 0, value, at);
                same = new CoreChoose(
                    new CorePrimitive(CoreOperation.MapContains, [new CoreRead(right, at), current], CoreType.Bool, at),
                    Same(value, mine, theirs, at),
                    False(at),
                    at);
                break;
            case CoreTypeKind.Set:
                same = new CorePrimitive(CoreOperation.SetContains, [new CoreRead(right, at), current], CoreType.Bool, at);
                break;
            default:
                var other = new CorePrimitive(CoreOperation.ListGet, [new CoreRead(right, at), new CoreRead(index, at)], walked.Arguments[0], at);
                same = Same(walked.Arguments[0], current, other, at);
                break;
        }

        List<CoreStatement> body =
        [
            new CoreIf(
                new CorePrimitive(
                    CoreOperation.NotEqual,
                    [new CorePrimitive(length, [new CoreRead(left, at)], CoreType.IntType, at), new CorePrimitive(length, [new CoreRead(right, at)], CoreType.IntType, at)],
                    CoreType.Bool,
                    at),
                [new CoreJump(CoreJumpKind.Return, null, False(at), at)],
                [],
                at),
            new CoreSet(items, itemsOf, at),
            new CoreSet(index, Int(0, at), at),
            new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [source], CoreType.IntType, at), at),
            Walk(index, count, [new CoreIf(new CorePrimitive(CoreOperation.Not, [same], CoreType.Bool, at), [new CoreJump(CoreJumpKind.Return, null, False(at), at)], [], at)], at),
            new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, true, at), at),
        ];
        return new CoreFunction(CoreDataNames.EqualsFunction(type.Name), CoreFunctionKind.Function, false, [left, right], CoreType.Bool, [left, right, index, count, items], body, at, at) { TypeParameters = ParametersIn(type) };
    }

    private static CoreFunction TextOf(CoreType type, CoreType? option)
    {
        TextSpan at = default;
        var value = new CoreLocal(0, "value", type, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(1, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(2, "count", CoreType.IntType, CoreLocalKind.Var, at);
        var text = new CoreLocal(3, "text", CoreType.Text, CoreLocalKind.Var, at);
        bool isMap = type.Kind == CoreTypeKind.Map;
        bool isSet = type.Kind == CoreTypeKind.Set;
        CoreType walked = isMap || isSet ? CoreType.ListOf(type.Arguments[0]) : type;
        var items = new CoreLocal(4, "items", walked, CoreLocalKind.Var, at);
        CoreExpression source = isMap || isSet ? new CoreRead(items, at) : new CoreRead(value, at);
        var current = new CorePrimitive(CoreOperation.ListGet, [source, new CoreRead(index, at)], walked.Arguments[0], at);
        var pieces = new List<CoreExpression> { new CoreRead(text, at), ItemText(walked.Arguments[0], current, at) };
        if (isMap)
        {
            CoreType entry = type.Arguments[1];
            var found = new CorePrimitive(CoreOperation.MapGet, [new CoreRead(value, at), current], option ?? CoreBuiltInData.OptionType(entry), at);
            pieces.Add(new CoreConstant(CoreType.Text, ": ", at));
            pieces.Add(ItemText(entry, new CoreGetField(found, BuiltInTypes.Some, 0, entry, at), at));
        }

        var separator = new CoreIf(
            new CorePrimitive(CoreOperation.Greater, [new CoreRead(index, at), Int(0, at)], CoreType.Bool, at),
            [new CoreSet(text, new CorePrimitive(CoreOperation.Concat, [new CoreRead(text, at), new CoreConstant(CoreType.Text, ", ", at)], CoreType.Text, at), at)],
            [],
            at);
        var add = new CoreSet(text, new CorePrimitive(CoreOperation.Concat, pieces, CoreType.Text, at), at);
        var body = new List<CoreStatement>();
        if (isMap)
        {
            body.Add(new CoreIf(
                new CorePrimitive(CoreOperation.Equal, [new CorePrimitive(CoreOperation.MapLength, [new CoreRead(value, at)], CoreType.IntType, at), Int(0, at)], CoreType.Bool, at),
                [new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Text, "[:]", at), at)],
                [],
                at));
        }

        if (isMap)
        {
            body.Add(new CoreSet(items, new CorePrimitive(CoreOperation.MapKeys, [new CoreRead(value, at)], walked, at), at));
        }

        if (isSet)
        {
            body.Add(new CoreSet(items, new CorePrimitive(CoreOperation.SetItems, [new CoreRead(value, at)], walked, at), at));
        }

        body.Add(new CoreSet(text, new CoreConstant(CoreType.Text, isSet ? "Set([" : "[", at), at));
        body.Add(new CoreSet(index, Int(0, at), at));
        body.Add(new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [source], CoreType.IntType, at), at));
        body.Add(Walk(index, count, [separator, add], at));
        body.Add(new CoreJump(CoreJumpKind.Return, null, new CorePrimitive(CoreOperation.Concat, [new CoreRead(text, at), new CoreConstant(CoreType.Text, isSet ? "])" : "]", at)], CoreType.Text, at), at));
        return new CoreFunction(CoreDataNames.TextFunction(type.Name), CoreFunctionKind.Function, false, [value], CoreType.Text, [value, index, count, text, items], body, at, at) { TypeParameters = ParametersIn(type) };
    }

    private static CoreLoop Walk(CoreLocal index, CoreLocal count, IReadOnlyList<CoreStatement> body, TextSpan at) =>
        new(
            0,
            [],
            new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(count, at)], CoreType.Bool, at),
            body,
            [new CoreSet(index, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), Int(1, at)], CoreType.IntType, at) { IsLoopIncrement = true }, at)],
            at);

    private static CoreConstant Int(long value, TextSpan at) => new(CoreType.IntType, value, at);

    private static CoreConstant False(TextSpan at) => new(CoreType.Bool, false, at);
}
