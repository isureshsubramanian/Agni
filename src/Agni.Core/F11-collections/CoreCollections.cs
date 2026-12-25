using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static class CoreCollectionNames
{
    public const string ContainsPrefix = "$contains$";

    public static string ContainsFunction(CoreType list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return ContainsPrefix + list.Arguments[0].Name;
    }

    public static bool CannotCompare(CoreType type, IReadOnlyDictionary<string, CoreDataType> types)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(types);
        return Holds(type, types, printing: false, new HashSet<string>(StringComparer.Ordinal));
    }

    public static bool CannotPrint(CoreType type, IReadOnlyDictionary<string, CoreDataType> types)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(types);
        return Holds(type, types, printing: true, new HashSet<string>(StringComparer.Ordinal));
    }

    private static bool Holds(CoreType type, IReadOnlyDictionary<string, CoreDataType> types, bool printing, HashSet<string> seen)
    {
        if (type.Kind is CoreTypeKind.TypeParameter or CoreTypeKind.Function or CoreTypeKind.Captures or CoreTypeKind.Seq)
        {
            return true;
        }

        if (!printing && type.Kind == CoreTypeKind.Interface)
        {
            return true;
        }

        if (type.IsComposite)
        {
            return type.Arguments.Any(a => Holds(a, types, printing, seen));
        }

        if (!type.IsData || !seen.Add(type.Name))
        {
            return false;
        }

        if ((CoreBuiltInData.IsOption(type) || CoreBuiltInData.IsResult(type))
            && type.Arguments.Any(a => Holds(a, types, printing, seen)))
        {
            return true;
        }

        return types.TryGetValue(type.Name, out CoreDataType? data)
            && (data.IsKeeper || data.Cases.SelectMany(c => c.Fields).Any(f => Holds(f.Type, types, printing, seen)));
    }
}

public sealed class LiftedFunctions
{
    public const string Prefix = "$fn$";

    public LiftedFunctions() : this(CoreNames.SingleFile)
    {
    }

    internal LiftedFunctions(CoreNames names, JsonHelpers? json = null) : this(names, [], json)
    {
    }

    private LiftedFunctions(CoreNames names, Dictionary<string, (CheckedFile File, CoreNames Names)> specializations, JsonHelpers? json)
    {
        Names = names;
        Entry = new EntryChecks(Functions, names);
        Json = json ?? new JsonHelpers(Functions, names);
        Specializations = specializations;
    }

    public List<CoreFunction> Functions { get; } = [];

    internal Dictionary<string, (CheckedFile File, CoreNames Names)> Specializations { get; }

    internal LiftedFunctions WithNames(CoreNames names) => new(names, Specializations, Json);

    internal CoreNames Names { get; }

    internal EntryChecks Entry { get; }

    internal JsonHelpers Json { get; }

    private int _next;

    public string NextName(string owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _next++;
        return Prefix + owner + "$" + _next.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public string NextPromiseName(string owner, string kind)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _next++;
        return owner + "$" + kind + "$" + _next.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

public static partial class CoreLowering
{
    private static IEnumerable<CoreFunction> ContainsHelpers(CheckedFile file, CoreNames names)
    {
        var made = new Dictionary<string, CoreType>(StringComparer.Ordinal);
        foreach (SyntaxNode call in file.Tree.Root.DescendantNodesAndSelf().Where(n => n.Kind == SyntaxKind.CallExpression))
        {
            if (file.SymbolOf(call) is FunctionSymbol { Collection: CollectionOperation.ListContains }
                && call.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } callee
                && callee.ChildNodes().FirstOrDefault(n => SyntaxFacts.IsExpression(n.Kind)) is { } target)
            {
                CoreType list = names.TypeOf(file.TypeOf(target));
                made.TryAdd(CoreCollectionNames.ContainsFunction(list), list);
            }
        }

        return made.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => ContainsHelper(p.Key, p.Value));
    }

    private static CoreFunction ContainsHelper(string name, CoreType list)
    {
        TextSpan at = default;
        CoreType item = list.Arguments[0];
        var items = new CoreLocal(0, "items", list, CoreLocalKind.Parameter, at);
        var wanted = new CoreLocal(1, "item", item, CoreLocalKind.Parameter, at);
        var index = new CoreLocal(2, "index", CoreType.IntType, CoreLocalKind.Var, at);
        var count = new CoreLocal(3, "count", CoreType.IntType, CoreLocalKind.Var, at);
        var current = new CorePrimitive(CoreOperation.ListGet, [new CoreRead(items, at), new CoreRead(index, at)], item, at);
        CoreExpression same = Same(item, current, new CoreRead(wanted, at), at);
        var found = new CoreIf(same, [new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, true, at), at)], [], at);
        var loop = new CoreLoop(
            0,
            [],
            new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(count, at)], CoreType.Bool, at),
            [found],
            [new CoreSet(index, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at) { IsLoopIncrement = true }, at)],
            at);
        List<CoreStatement> body =
        [
            new CoreSet(index, new CoreConstant(CoreType.IntType, 0L, at), at),
            new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(items, at)], CoreType.IntType, at), at),
            loop,
            new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Bool, false, at), at),
        ];
        return new CoreFunction(name, CoreFunctionKind.Function, false, [items, wanted], CoreType.Bool, [items, wanted, index, count], body, at, at) { TypeParameters = ParametersIn(list) };
    }
}
