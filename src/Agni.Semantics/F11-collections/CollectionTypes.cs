using System.Runtime.CompilerServices;
using Agni.Diagnostics;

namespace Agni.Semantics;

public enum CollectionOperation
{
    None,

    ListPush,
    SetAdd,
    SetRemove,

    ListContains,

    MapGet,

    MapSet,

    MapContains,

    ListGet,

    ListSet,

    SetContains,

    SetMake,

    ListJoin,
}

public static class CollectionTypes
{
    public const string ListName = "List";

    public const string MapName = "Map";

    public const string SetName = "Set";

    public const string LengthName = "length";

    public const string JoinName = "join";

    private static readonly Lock Gate = new();
    private static readonly ConditionalWeakTable<AgniType, AgniType> Lists = new();
    private static readonly ConditionalWeakTable<AgniType, Dictionary<AgniType, AgniType>> Maps = new();
    private static readonly ConditionalWeakTable<AgniType, Dictionary<string, FunctionSymbol>> Methods = new();
    private static readonly ConditionalWeakTable<AgniType, AgniType> Sets = new();
    private static readonly Dictionary<FunctionKey, AgniType> Functions = [];

    public static FunctionSymbol SetMaker { get; } = new(
        SetName,
        [new ParameterSymbol("items", AgniType.Error, ParameterMarker.None, null, default(TextSpan))],
        AgniType.Error,
        isPublic: true,
        declaration: null,
        nameSpan: default,
        isBuiltIn: true)
    {
        Collection = CollectionOperation.SetMake,
    };

    public static AgniType SetOf(AgniType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.IsError || element.Kind == TypeKind.Nothing)
        {
            return AgniType.Error;
        }

        lock (Gate)
        {
            if (!Sets.TryGetValue(element, out AgniType? set))
            {
                set = AgniType.ForCollection(TypeKind.Set, $"{SetName}<{element.Name}>", null, element);
                Sets.Add(element, set);
            }

            return set;
        }
    }

    public static AgniType FunctionOf(IReadOnlyList<AgniType> parameters, AgniType result)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(result);
        if (result.IsError || parameters.Any(p => p.IsError || p.Kind == TypeKind.Nothing))
        {
            return AgniType.Error;
        }

        var key = new FunctionKey([.. parameters, result]);
        lock (Gate)
        {
            if (!Functions.TryGetValue(key, out AgniType? function))
            {
                string name = "fn(" + string.Join(", ", parameters.Select(p => p.Name)) + ")" + (result.Kind == TypeKind.Nothing ? string.Empty : " -> " + result.Name);
                function = AgniType.ForFunction(name, parameters, result);
                Functions.Add(key, function);
            }

            return function;
        }
    }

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
        return type.Plain.Kind is TypeKind.IntType or TypeKind.Text or TypeKind.Byte or TypeKind.Bool or TypeKind.Error;
    }

    public static bool IsMethodName(string name) => name is "push" or "contains" or "get" or "set" or "add" or "remove" or JoinName;

    public static FunctionSymbol? FindMethod(AgniType receiver, string name)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        if (!receiver.IsCollection && !receiver.IsSet)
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
        return receiver.Kind switch
        {
            TypeKind.Map => "'.get(key)', 'mut .set(key, value)', '.contains(key)' and '.length'",
            TypeKind.Set => "'.contains(item)' and '.length'",
            TypeKind.List when TextMethods.IsText(receiver.Element!) => "'mut .push(item)', '.get(i)', 'mut .set(i, item)', '.contains(item)', '.join(separator)', '.length', '[i]' and '[a..b]'",
            _ => "'mut .push(item)', '.get(i)', 'mut .set(i, item)', '.contains(item)', '.length', '[i]' and '[a..b]'",
        };
    }

    internal static bool ContainsSequence(AgniType type) =>
        Find(type, static t => t.Kind == TypeKind.Seq, new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;

    internal static bool ContainsTypeParameter(AgniType type) =>
        Find(type, static t => t.Kind == TypeKind.TypeParameter, new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;

    internal static bool ContainsInterface(AgniType type) =>
        Find(type, static t => t.Kind == TypeKind.Interface, new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;

    internal static IReadOnlyList<InterfaceSymbol> InterfacesIn(AgniType type)
    {
        var found = new List<InterfaceSymbol>();
        _ = Find(type, t =>
        {
            if (t.Interface is { } declared)
            {
                found.Add(declared);
            }

            return false;
        }, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));
        return found;
    }

    public static bool MayPrintInterface(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type, static t => t.Kind is TypeKind.Interface or TypeKind.TypeParameter,
            new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;
    }

    internal static bool ContainsForeignObject(AgniType type) =>
        Find(type, static t => t.Kind == TypeKind.ForeignObject, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), includeSequenceItems: true) is not null;

    internal static bool CannotShareWithTasks(AgniType type) => ContainsForeignObject(type) || ContainsSequence(type);

    internal static bool ContainsForeignStruct(AgniType type) =>
        Find(type, static t => t.ForeignClrValueType is not null, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), includeSequenceItems: true) is not null;

    internal static bool CanPassAsForeignObject(AgniType type) =>
        Find(type, static t => t.Kind is TypeKind.ForeignObject or TypeKind.Database or TypeKind.TypeParameter or TypeKind.Function or TypeKind.Seq or TypeKind.Interface
            || t.Data is { IsKeeper: true }, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), includeSequenceItems: true) is null;

    internal static bool ContainsGenericForeignObject(AgniType type) =>
        Find(type, static t => t.ForeignObject is { Arity: > 0 }, new HashSet<AgniType>(ReferenceEqualityComparer.Instance), includeSequenceItems: true) is not null;

    public static bool CannotCompare(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ContainsForeignObject(type) || ContainsInterface(type) || Holds(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));
    }

    internal static bool ProvidesEquality(AgniType type) =>
        Find(type, static t => t.Kind is TypeKind.Nothing or TypeKind.Seq or TypeKind.Function or TypeKind.Interface or TypeKind.ForeignObject or TypeKind.Database
            || t.Data is { IsKeeper: true }
            || t.Kind == TypeKind.TypeParameter && t.Limit != TypeParameterLimit.Equal && t.Limit != TypeParameterLimit.Ordered,
            new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is null;

    public static bool CannotPrint(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type, static t => t.Kind == TypeKind.Function, new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;
    }

    public static string UndecidedPart(AgniType type, bool printing)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Find(type, t => t.Kind == TypeKind.Function || !printing && (t.Kind is TypeKind.Interface or TypeKind.TypeParameter), new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) switch
        {
            { Kind: TypeKind.Interface } => "interface values cannot be compared; use a type parameter with the limit 'T: Equal'",
            { Kind: TypeKind.Set } => "how a set prints is not decided yet",
            { Kind: TypeKind.Function } => printing ? "how a function value prints is not decided yet" : "whether two function values can be compared is not decided yet",
            _ => printing ? "how a value of a type parameter prints is not decided yet" : "comparing values of a type parameter is not decided yet",
        };
    }

    public static bool HoldsTypeParameter(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.TypeParameter => true,
            TypeKind.List or TypeKind.Option or TypeKind.Set or TypeKind.Seq => HoldsTypeParameter(type.Element!),
            TypeKind.Function => HoldsTypeParameter(type.Element!) || type.Parameters.Any(HoldsTypeParameter),
            TypeKind.Map => HoldsTypeParameter(type.Key!) || HoldsTypeParameter(type.Element!),
            TypeKind.Result => HoldsTypeParameter(type.Element!) || HoldsTypeParameter(type.Failure!),
            _ => false,
        };
    }

    private static bool Holds(AgniType type, HashSet<AgniType> seen) => Find(type, IsUndecided, seen) is not null;

    private static bool IsUndecided(AgniType type) => type.Kind is TypeKind.TypeParameter or TypeKind.Function;

    internal static AgniType? Find(AgniType type, Func<AgniType, bool> matches, HashSet<AgniType> seen, bool includeSequenceItems = false)
    {
        if (matches(type))
        {
            return type;
        }

        if (type.Kind is TypeKind.List or TypeKind.Set or TypeKind.Option || includeSequenceItems && type.Kind == TypeKind.Seq)
        {
            return Find(type.Element!, matches, seen, includeSequenceItems);
        }

        if (type.Kind is TypeKind.Map)
        {
            return Find(type.Key!, matches, seen, includeSequenceItems) ?? Find(type.Element!, matches, seen, includeSequenceItems);
        }

        if (type.Kind is TypeKind.Result)
        {
            return (type.Element is { Kind: not TypeKind.Nothing } element ? Find(element, matches, seen, includeSequenceItems) : null)
                ?? (type.Failure is { } failure ? Find(failure, matches, seen, includeSequenceItems) : null);
        }

        if (!type.IsData || !seen.Add(type) || type.Data is null)
        {
            return null;
        }

        foreach (FieldSymbol field in type.Data.Cases.SelectMany(c => c.Fields))
        {
            if (Find(field.Type, matches, seen, includeSequenceItems) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static Dictionary<string, FunctionSymbol> MakeMethods(AgniType receiver)
    {
        var methods = new Dictionary<string, FunctionSymbol>(StringComparer.Ordinal);
        if (receiver.Kind == TypeKind.List)
        {
            AgniType item = receiver.Element!;
            methods.Add("push", Method("push", [("item", item)], AgniType.Nothing, CollectionOperation.ListPush, changes: true));
            methods.Add("contains", Method("contains", [("item", item)], AgniType.Bool, CollectionOperation.ListContains, changes: false));
            methods.Add("get", Method("get", [("index", AgniType.IntType)], BuiltInTypes.OptionOf(item), CollectionOperation.ListGet, changes: false));
            methods.Add("set", Method("set", [("index", AgniType.IntType), ("item", item)], AgniType.Nothing, CollectionOperation.ListSet, changes: true));
            if (TextMethods.IsText(item))
            {
                methods.Add(JoinName, Method(JoinName, [("separator", AgniType.Text)], AgniType.Text, CollectionOperation.ListJoin, changes: false));
            }

            return methods;
        }

        if (receiver.Kind == TypeKind.Set)
        {
            methods.Add("add", Method("add", [("item", receiver.Element!)], AgniType.Nothing, CollectionOperation.SetAdd, changes: true));
            methods.Add("remove", Method("remove", [("item", receiver.Element!)], AgniType.Nothing, CollectionOperation.SetRemove, changes: true));
            methods.Add("contains", Method("contains", [("item", receiver.Element!)], AgniType.Bool, CollectionOperation.SetContains, changes: false));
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

    private sealed class FunctionKey(AgniType[] parts) : IEquatable<FunctionKey>
    {
        private readonly AgniType[] _parts = parts;

        public bool Equals(FunctionKey? other) =>
            other is not null && other._parts.Length == _parts.Length && _parts.Zip(other._parts).All(static p => ReferenceEquals(p.First, p.Second));

        public override bool Equals(object? obj) => Equals(obj as FunctionKey);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            foreach (AgniType part in _parts)
            {
                hash.Add(RuntimeHelpers.GetHashCode(part));
            }

            return hash.ToHashCode();
        }
    }
}
