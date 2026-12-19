using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static class CoreNamedProperties
{
    public const string Prefix = "$property$";

    public static string FunctionName(string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return Prefix + property;
    }

    public static bool IsProperty(string functionName)
    {
        ArgumentNullException.ThrowIfNull(functionName);
        return functionName.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public static string? PropertyOf(string functionName)
    {
        ArgumentNullException.ThrowIfNull(functionName);
        return IsProperty(functionName) ? functionName[Prefix.Length..] : null;
    }
}

public static partial class CoreLowering
{
    private static readonly CoreType IntList = CoreType.ListOf(CoreType.IntType);

    private static IEnumerable<CoreFunction> PropertyHelpers(CheckedFile file)
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode call in file.Tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
        {
            if (file.SymbolOf(call) is FunctionSymbol function && NamedProperties.IsProperty(function))
            {
                used.Add(function.Name);
            }
        }

        foreach (string name in used)
        {
            yield return string.Equals(name, NamedProperties.IsSortedName, StringComparison.Ordinal) ? IsSortedHelper() : SameItemsHelper();
        }
    }

    private static CoreFunction IsSortedHelper()
    {
        TextSpan at = default;
        var values = new CoreLocal(0, "values", IntList, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(1, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(2, "count", CoreType.IntType, CoreLocalKind.Var, at);
        CoreExpression previous = Item(values, Minus(new CoreRead(index, at), at), at);
        CoreExpression current = Item(values, new CoreRead(index, at), at);
        var unordered = new CoreIf(
            new CorePrimitive(CoreOperation.Greater, [previous, current], CoreType.Bool, at),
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
        return new CoreFunction(CoreNamedProperties.FunctionName(NamedProperties.IsSortedName), CoreFunctionKind.Function, false, [values], CoreType.Bool, [values, index, count], body, at, at);
    }

    private static CoreFunction SameItemsHelper()
    {
        TextSpan at = default;
        var first = new CoreLocal(0, "first", IntList, CoreLocalKind.Parameter, at);
        var second = new CoreLocal(1, "second", IntList, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(2, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(3, "count", CoreType.IntType, CoreLocalKind.Var, at);
        var inner = new CoreLocal(4, "inner", CoreType.IntType, CoreLocalKind.Var, at);
        var inFirst = new CoreLocal(5, "in_first", CoreType.IntType, CoreLocalKind.Var, at);
        var inSecond = new CoreLocal(6, "in_second", CoreType.IntType, CoreLocalKind.Var, at);
        var wanted = new CoreLocal(7, "wanted", CoreType.IntType, CoreLocalKind.Var, at);
        CoreStatement CountIn(CoreLocal list, CoreLocal tally) => new CoreIf(
            new CorePrimitive(CoreOperation.Equal, [Item(list, new CoreRead(inner, at), at), new CoreRead(wanted, at)], CoreType.Bool, at),
            [new CoreSet(tally, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(tally, at), Int(1, at)], CoreType.IntType, at), at)],
            [],
            at);
        List<CoreStatement> each =
        [
            new CoreSet(wanted, Item(first, new CoreRead(index, at), at), at),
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
            new CoreSet(index, Int(0, at), at),
            new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(first, at)], CoreType.IntType, at), at),
            Walk(index, count, each, at),
            ReturnBool(true, at),
        ];
        return new CoreFunction(
            CoreNamedProperties.FunctionName(NamedProperties.SameItemsName),
            CoreFunctionKind.Function,
            false,
            [first, second],
            CoreType.Bool,
            [first, second, index, count, inner, inFirst, inSecond, wanted],
            body,
            at,
            at);
    }

    private static CorePrimitive Item(CoreLocal list, CoreExpression index, TextSpan at) =>
        new(CoreOperation.ListGet, [new CoreRead(list, at), index], CoreType.IntType, at);

    private static CorePrimitive Minus(CoreExpression value, TextSpan at) =>
        new(CoreOperation.SubtractInt, [value, Int(1, at)], CoreType.IntType, at);

    private static CoreJump ReturnBool(bool value, TextSpan at) =>
        new(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, value, at), at);
}
