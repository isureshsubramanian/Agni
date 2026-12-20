using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static class CoreNamedProperties
{
    public const string Prefix = "$property$";

    public static string FunctionName(string property, CoreType item)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(item);
        return Prefix + property + "$" + item.Name;
    }

    public static bool IsProperty(string functionName)
    {
        ArgumentNullException.ThrowIfNull(functionName);
        return functionName.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public static string? PropertyOf(string functionName)
    {
        ArgumentNullException.ThrowIfNull(functionName);
        if (!IsProperty(functionName))
        {
            return null;
        }

        string rest = functionName[Prefix.Length..];
        int end = rest.IndexOf('$', StringComparison.Ordinal);
        return end < 0 ? rest : rest[..end];
    }
}

public static partial class CoreLowering
{
    private static List<CoreFunction> PropertyHelpers(CheckedFile file, IReadOnlyDictionary<string, CoreDataType> types, CoreNames names)
    {
        var used = new SortedDictionary<string, CoreFunction>(StringComparer.Ordinal);
        foreach (SyntaxNode call in file.Tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
        {
            if (file.SymbolOf(call) is not FunctionSymbol function || !NamedProperties.IsProperty(function)
                || new CallSyntax(call).Arguments.Take(1).ToArray() is not [var first]
                || file.TypeOf(first.Value) is not { Kind: TypeKind.List } list)
            {
                continue;
            }

            CoreType item = names.TypeOf(list.Element!);
            if (item.HoldsTypeParameter)
            {
                continue;
            }

            string name = CoreNamedProperties.FunctionName(function.Name, item);
            if (!used.ContainsKey(name))
            {
                used.Add(name, string.Equals(function.Name, NamedProperties.IsSortedName, StringComparison.Ordinal) ? IsSortedHelper(name, item) : SameItemsHelper(name, item, types, used));
            }
        }

        return [.. used.Values];
    }

    private static CoreFunction IsSortedHelper(string name, CoreType item)
    {
        TextSpan at = default;
        var values = new CoreLocal(0, "values", CoreType.ListOf(item), CoreLocalKind.Parameter, at);
        var index = new CoreLocal(1, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(2, "count", CoreType.IntType, CoreLocalKind.Var, at);
        CoreExpression previous = Item(values, item, Minus(new CoreRead(index, at), at), at);
        CoreExpression current = Item(values, item, new CoreRead(index, at), at);
        CoreExpression inOrder = item.Kind == CoreTypeKind.Text
            ? new CorePrimitive(CoreOperation.LessEqual, [new CorePrimitive(CoreOperation.CompareText, [previous, current], CoreType.IntType, at), Int(0, at)], CoreType.Bool, at)
            : new CorePrimitive(CoreOperation.LessEqual, [previous, current], CoreType.Bool, at);
        var unordered = new CoreIf(
            new CorePrimitive(CoreOperation.Not, [inOrder], CoreType.Bool, at),
            [ReturnBool(false, at)],
            [],
            at);
        List<CoreStatement> body =
        [
            new CoreSet(index, Int(1, at), at),
            new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(values, at)], CoreType.IntType, at), at),
        ];
        if (item.Kind == CoreTypeKind.FloatType)
        {
            var singleton = new CorePrimitive(CoreOperation.Equal, [new CoreRead(count, at), Int(1, at)], CoreType.Bool, at);
            var nan = new CorePrimitive(CoreOperation.FloatIsNaN, [Item(values, item, Int(0, at), at)], CoreType.Bool, at);
            body.Add(new CoreIf(singleton, [Return(new CorePrimitive(CoreOperation.Not, [nan], CoreType.Bool, at), at)], [], at));
        }

        body.Add(Walk(index, count, [unordered], at));
        body.Add(ReturnBool(true, at));
        return new CoreFunction(name, CoreFunctionKind.Function, false, [values], CoreType.Bool, [values, index, count], body, at, at);
    }

    private static CoreFunction SameItemsHelper(
        string name, CoreType item, IReadOnlyDictionary<string, CoreDataType> types, SortedDictionary<string, CoreFunction> helpers)
    {
        TextSpan at = default;
        CoreType list = CoreType.ListOf(item);
        var first = new CoreLocal(0, "first", list, CoreLocalKind.Parameter, at);
        var second = new CoreLocal(1, "second", list, CoreLocalKind.Parameter, at);
        string equal = item.IsData || item.IsComposite ? CoreDataNames.EqualsFunction(item.Name) : CoreNamedProperties.Prefix + "item_equal$" + item.Name;
        if (!item.IsData && !item.IsComposite)
        {
            var left = new CoreLocal(0, "left", item, CoreLocalKind.Parameter, at);
            var right = new CoreLocal(1, "right", item, CoreLocalKind.Parameter, at);
            helpers.Add(equal, new CoreFunction(equal, CoreFunctionKind.Function, false, [left, right], CoreType.Bool, [left, right],
                [Return(Same(item, new CoreRead(left, at), new CoreRead(right, at), at), at)], at, at));
        }

        string hash = new ItemHashHelpers(types, helpers).Make(item);
        var count = new CorePrimitive(CoreOperation.ListSameItems,
            [
                new CoreRead(first, at),
                new CoreRead(second, at),
                new CoreFunctionValue(hash, null, CoreType.FunctionOf([item], CoreType.IntType), at),
                new CoreFunctionValue(equal, null, CoreType.FunctionOf([item, item], CoreType.Bool), at),
            ], CoreType.Bool, at);
        return new CoreFunction(name, CoreFunctionKind.Function, false, [first, second], CoreType.Bool, [first, second], [Return(count, at)], at, at);
    }

    private static CoreJump Return(CoreExpression value, TextSpan at) => new(CoreJumpKind.Return, null, value, at);

    private static CorePrimitive Item(CoreLocal list, CoreType item, CoreExpression index, TextSpan at) =>
        new(CoreOperation.ListGet, [new CoreRead(list, at), index], item, at);

    private static CorePrimitive Minus(CoreExpression value, TextSpan at) =>
        new(CoreOperation.SubtractInt, [value, Int(1, at)], CoreType.IntType, at);

    private static CoreJump ReturnBool(bool value, TextSpan at) =>
        new(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, value, at), at);
}
