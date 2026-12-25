using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

internal static class PageCutHelper
{
    public const string Prefix = "$page$cut$";

    private const string NotRising = "the markers of a page do not rise: 'cut' got the marker ";

    private const string NotRisingEnd = ", so rows would be skipped or repeated. Read the rows ordered by the marker after page.after, as in 'where id > $1 order by id limit $2'";

    public static string Make(CoreType page, CoreType request, CoreType rows, CoreType key, CoreType next, string? module, TextSpan at, List<CoreFunction> into)
    {
        string name = Prefix + page.Name + "$" + module + "$" + at.Start.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!into.Exists(function => string.Equals(function.Name, name, StringComparison.Ordinal)))
        {
            into.Add(Build(name, page, request, rows, key, next, at));
        }

        return name;
    }

    private static CoreFunction Build(string name, CoreType page, CoreType request, CoreType rows, CoreType key, CoreType next, TextSpan written)
    {
        TextSpan at = default;
        CoreType item = rows.Arguments[0];
        var given = new CoreLocal(0, "page", request, CoreLocalKind.Parameter, at);
        var read = new CoreLocal(1, "rows", rows, CoreLocalKind.Parameter, at);
        var marker = new CoreLocal(2, "key", key, CoreLocalKind.Parameter, at);
        var count = new CoreLocal(3, "count", CoreType.IntType, CoreLocalKind.Var, at);
        var limit = new CoreLocal(4, "limit", CoreType.IntType, CoreLocalKind.Var, at);
        var last = new CoreLocal(5, "last", CoreType.IntType, CoreLocalKind.Var, at);
        var index = new CoreLocal(6, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var found = new CoreLocal(7, "marker", CoreType.IntType, CoreLocalKind.Var, at);
        var kept = new CoreLocal(8, "kept", rows, CoreLocalKind.Var, at);
        var following = new CoreLocal(9, "next", next, CoreLocalKind.Var, at);
        CoreExpression Int(long value) => new CoreConstant(CoreType.IntType, value, at);
        CoreExpression Read(CoreLocal local) => new CoreRead(local, at);
        CoreExpression Do(CoreOperation operation, CoreType type, params CoreExpression[] values) => new CorePrimitive(operation, values, type, at);
        CoreExpression MarkerAt(CoreExpression place) => Do(CoreOperation.CallValue, CoreType.IntType, Read(marker), Do(CoreOperation.ListGet, item, Read(read), place));
        CoreStatement Set(CoreLocal local, CoreExpression value) => new CoreSet(local, value, at);

        CoreExpression message = Do(CoreOperation.Concat, CoreType.Text,
            new CoreConstant(CoreType.Text, NotRising, at), Do(CoreOperation.TextOf, CoreType.Text, Read(found)),
            new CoreConstant(CoreType.Text, " after ", at), Do(CoreOperation.TextOf, CoreType.Text, Read(last)),
            new CoreConstant(CoreType.Text, NotRisingEnd, at));
        List<CoreStatement> body =
        [
            Set(count, Do(CoreOperation.ListLength, CoreType.IntType, Read(read))),
            Set(limit, new CoreGetField(Read(given), PageNames.RequestName, 1, CoreType.IntType, at)),
            Set(last, new CoreGetField(Read(given), PageNames.RequestName, 0, CoreType.IntType, at)),
            Set(index, Int(0)),
            new CoreLoop(
                0,
                [],
                Do(CoreOperation.Less, CoreType.Bool, Read(index), Read(count)),
                [
                    Set(found, MarkerAt(Read(index))),
                    new CoreIf(Do(CoreOperation.LessEqual, CoreType.Bool, Read(found), Read(last)), [new CoreCheck(CoreCheckKind.Failed, message, string.Empty, written)], [], at),
                    Set(last, Read(found)),
                ],
                [Set(index, new CorePrimitive(CoreOperation.AddInt, [Read(index), Int(1)], CoreType.IntType, at) { IsLoopIncrement = true })],
                at)
            {
                Counter = new CoreLoopCounter(index, count),
            },
            new CoreIf(
                Do(CoreOperation.Greater, CoreType.Bool, Read(count), Read(limit)),
                [
                    Set(kept, Do(CoreOperation.ListSlice, rows, Read(read), Int(0), Read(limit))),
                    Set(following, new CoreConstruct(next, BuiltInTypes.Some, [MarkerAt(Do(CoreOperation.SubtractInt, CoreType.IntType, Read(limit), Int(1)))], at)),
                ],
                [
                    Set(kept, Read(read)),
                    Set(following, new CoreConstruct(next, BuiltInTypes.None, [], at)),
                ],
                at),
            new CoreJump(CoreJumpKind.Return, null, new CoreConstruct(page, PageNames.PageName, [Read(kept), Read(following)], at), at),
        ];
        return new CoreFunction(name, CoreFunctionKind.Function, false, [given, read, marker], page,
            [given, read, marker, count, limit, last, index, found, kept, following], body, at, at);
    }
}
