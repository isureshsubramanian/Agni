using System.Runtime.CompilerServices;
using Agni.Diagnostics;

namespace Agni.Semantics;

public enum CollectionOperation
{
    None,

    ListPush,

    ListContains,

    MapGet,

    MapSet,

    MapContains,
}

public static class CollectionTypes
{
    public const string ListName = "List";

    public const string MapName = "Map";

    public const string SetName = "Set";

    public const string LengthName = "length";

    private static readonly Lock Gate = new();
    private static readonly ConditionalWeakTable<AgniType, AgniType> Lists = new();
    private static readonly ConditionalWeakTable<AgniType, Dictionary<AgniType, AgniType>> Maps = new();
    private static readonly ConditionalWeakTable<AgniType, Dictionary<string, FunctionSymbol>> Methods = new();

    public static AgniType ListOf(AgniType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsError || element.Kind == TypeKind.Nothing)
        {
            return AgniType.Error;
        }

        lock (Gate)
        {
            if (!Lists.TryGetValue(element, out AgniType? list))
            {
                list = AgniType.ForCollection(TypeKind.List, $"{ListName}<{element.Name}>", null, element);
                Lists.Add(element, list);
            }

            return list;
        }
    }

    public static AgniType MapOf(AgniType key, AgniType value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        if (key.IsError || value.IsError || key.Kind == TypeKind.Nothing || value.Kind == TypeKind.Nothing)
        {
            return AgniType.Error;
        }

        lock (Gate)
        {
            Dictionary<AgniType, AgniType> byValue = Maps.GetOrCreateValue(key);
            if (!byValue.TryGetValue(value, out AgniType? map))
            {
                map = AgniType.ForCollection(TypeKind.Map, $"{MapName}<{key.Name}, {value.Name}>", key, value);
                byValue.Add(value, map);
            }

            return map;
        }
    }

    public static bool IsKeyType(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind is TypeKind.IntType or TypeKind.Text or TypeKind.Byte or TypeKind.Bool or TypeKind.Error;
    }

    public static bool IsMethodName(string name) => name is "push" or "contains" or "get" or "set";

    public static FunctionSymbol? FindMethod(AgniType receiver, string name)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (!receiver.IsCollection)
        {
            return null;
        }

        lock (Gate)
        {
            if (!Methods.TryGetValue(receiver, out Dictionary<string, FunctionSymbol>? methods))
            {
                methods = MakeMethods(receiver);
                Methods.Add(receiver, methods);
            }

            return methods.TryGetValue(name, out FunctionSymbol? method) ? method : null;
        }
    }

    public static string MethodList(AgniType receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        return receiver.Kind == TypeKind.Map
            ? "'.get(key)', 'mut .set(key, value)', '.contains(key)' and '.length'"
            : "'mut .push(item)', '.contains(item)', '.length', '[i]' and '[a..b]'";
    }

    public static bool HoldsUndecided(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Holds(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));
    }

    public static bool HoldsTypeParameter(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.TypeParameter => true,
            TypeKind.List or TypeKind.Option => HoldsTypeParameter(type.Element!),
            TypeKind.Map => HoldsTypeParameter(type.Key!) || HoldsTypeParameter(type.Element!),
            TypeKind.Result => HoldsTypeParameter(type.Element!) || HoldsTypeParameter(type.Failure!),
            _ => false,
        };
    }

    private static bool Holds(AgniType type, HashSet<AgniType> seen)
    {
        if (type.IsCollection || type.Kind == TypeKind.TypeParameter)
        {
            return true;
        }

        if (type.Kind is TypeKind.Option or TypeKind.Result)
        {
            return Holds(type.Element!, seen) || (type.Failure is { } failure && Holds(failure, seen));
        }

        if (!type.IsData || !seen.Add(type) || type.Data is null)
        {
            return false;
        }

        return type.Data.Cases.SelectMany(c => c.Fields).Any(f => Holds(f.Type, seen));
    }

    private static Dictionary<string, FunctionSymbol> MakeMethods(AgniType receiver)
    {
        var methods = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
        if (receiver.Kind == TypeKind.List)
        {
            AgniType item = receiver.Element!;
            methods.Add("push", Method("push", [("item", item)], AgniType.Nothing, CollectionOperation.ListPush, changes: true));
            methods.Add("contains", Method("contains", [("item", item)], AgniType.Bool, CollectionOperation.ListContains, changes: false));
            return methods;
        }

        AgniType key = receiver.Key!;
        AgniType value = receiver.Element!;
        methods.Add("get", Method("get", [("key", key)], BuiltInTypes.OptionOf(value), CollectionOperation.MapGet, changes: false));
        methods.Add("set", Method("set", [("key", key), ("value", value)], AgniType.Nothing, CollectionOperation.MapSet, changes: true));
        methods.Add("contains", Method("contains", [("key", key)], AgniType.Bool, CollectionOperation.MapContains, changes: false));
        return methods;
    }

    private static FunctionSymbol Method(string name, (string Name, AgniType Type)[] parameters, AgniType result, CollectionOperation operation, bool changes) =>
        new(
            name,
            [.. parameters.Select(p => new ParameterSymbol(p.Name, p.Type, ParameterMarker.None, null, default(TextSpan)))],
            result,
            isPublic: true,
            declaration: null,
            nameSpan: default,
            isBuiltIn: true)
        {
            ChangesOwner = changes,
            Collection = operation,
        };
}
