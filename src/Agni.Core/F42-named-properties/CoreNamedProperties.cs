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
    private static List<CoreFunction> PropertyHelpers(CheckedFile file)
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

            CoreType item = TypeOf(list.Element!);
            string name = CoreNamedProperties.FunctionName(function.Name, item);
            if (!used.ContainsKey(name))
            {
                used.Add(name, string.Equals(function.Name, NamedProperties.IsSortedName, StringComparison.Ordinal) ? IsSortedHelper(name, item) : SameItemsHelper(name, item));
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
            Walk(index, count, [unordered], at),
            ReturnBool(true, at),
        ];
        return new CoreFunction(name, CoreFunctionKind.Function, false, [values], CoreType.Bool, [values, index, count], body, at, at);
    }

    private static CoreFunction SameItemsHelper(string name, CoreType item)
    {
        TextSpan at = default;
        CoreType listType = CoreType.ListOf(item);
        var first = new CoreLocal(0, "first", listType, CoreLocalKind.Parameter, at);
        var second = new CoreLocal(1, "second", listType, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(2, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(3, "count", CoreType.IntType, CoreLocalKind.Var, at);
        var inner = new CoreLocal(4, "inner", CoreType.IntType, CoreLocalKind.Var, at);
        var inFirst = new CoreLocal(5, "in_first", CoreType.IntType, CoreLocalKind.Var, at);
        var inSecond = new CoreLocal(6, "in_second", CoreType.IntType, CoreLocalKind.Var, at);
        var wanted = new CoreLocal(7, "wanted", item, CoreLocalKind.Var, at);
        CoreStatement CountIn(CoreLocal list, CoreLocal tally) => new CoreIf(
            Same(item, Item(list, item, new CoreRead(inner, at), at), new CoreRead(wanted, at), at),
            [new CoreSet(tally, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(tally, at), Int(1, at)], CoreType.IntType, at), at)],
            [],
            at);
        IEnumerable<CoreStatement> Pass(CoreLocal source)
        {
            List<CoreStatement> each =
            [
                new CoreSet(wanted, Item(source, item, new CoreRead(index, at), at), at),
                new CoreSet(inFirst, Int(0, at), at),
                new CoreSet(inSecond, Int(0, at), at),
                new CoreSet(inner, Int(0, at), at),
                Walk(inner, count, [CountIn(first, inFirst), CountIn(second, inSecond)], at),
                new CoreIf(
                    new CorePrimitive(CoreOperation.NotEqual, [new CoreRead(inFirst, at), new CoreRead(inSecond, at)], CoreType.Bool, at),
                    [ReturnBool(false, at)],
                    [],
                    at),
            ];
            yield return new CoreSet(index, Int(0, at), at);
            yield return Walk(index, count, each, at);
        }

        List<CoreStatement> body =
        [
            new CoreIf(
                new CorePrimitive(
                    CoreOperation.NotEqual,
                    [new CorePrimitive(CoreOperation.ListLength, [new CoreRead(first, at)], CoreType.IntType, at), new CorePrimitive(CoreOperation.ListLength, [new CoreRead(second, at)], CoreType.IntType, at)],
                    CoreType.Bool,
                    at),
                [ReturnBool(false, at)],
                [],
                at),
            new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(first, at)], CoreType.IntType, at), at),
            .. Pass(first),
            .. Pass(second),
            ReturnBool(true, at),
        ];
        return new CoreFunction(
            name,
            CoreFunctionKind.Function,
            false,
            [first, second],
            CoreType.Bool,
            [first, second, index, count, inner, inFirst, inSecond, wanted],
            body,
            at,
            at);
    }

    private static CorePrimitive Item(CoreLocal list, CoreType item, CoreExpression index, TextSpan at) =>
        new(CoreOperation.ListGet, [new CoreRead(list, at), index], item, at);

    private static CorePrimitive Minus(CoreExpression value, TextSpan at) =>
        new(CoreOperation.SubtractInt, [value, Int(1, at)], CoreType.IntType, at);

    private static CoreJump ReturnBool(bool value, TextSpan at) =>
        new(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, value, at), at);
}
