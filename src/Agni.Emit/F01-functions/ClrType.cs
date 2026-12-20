using System.Reflection.Metadata;

namespace Agni.Emit;

public enum ClrTypeKind
{
    Primitive = 0,
    Named = 1,
    GenericInstance = 2,
    GenericTypeParameter = 3,
    GenericMethodParameter = 4,
    Array = 5,
    ByReference = 6,
    Unsupported = 7,
    Defined = 8,
}

public sealed class ClrType : IEquatable<ClrType>
{
    private static readonly Dictionary<PrimitiveTypeCode, string> PrimitiveNames = new()
    {
        [PrimitiveTypeCode.Void] = "System.Void",
        [PrimitiveTypeCode.Boolean] = "System.Boolean",
        [PrimitiveTypeCode.Char] = "System.Char",
        [PrimitiveTypeCode.SByte] = "System.SByte",
        [PrimitiveTypeCode.Byte] = "System.Byte",
        [PrimitiveTypeCode.Int16] = "System.Int16",
        [PrimitiveTypeCode.UInt16] = "System.UInt16",
        [PrimitiveTypeCode.Int32] = "System.Int32",
        [PrimitiveTypeCode.UInt32] = "System.UInt32",
        [PrimitiveTypeCode.Int64] = "System.Int64",
        [PrimitiveTypeCode.UInt64] = "System.UInt64",
        [PrimitiveTypeCode.Single] = "System.Single",
        [PrimitiveTypeCode.Double] = "System.Double",
        [PrimitiveTypeCode.String] = "System.String",
        [PrimitiveTypeCode.Object] = "System.Object",
        [PrimitiveTypeCode.IntPtr] = "System.IntPtr",
        [PrimitiveTypeCode.UIntPtr] = "System.UIntPtr",
        [PrimitiveTypeCode.TypedReference] = "System.TypedReference",
    };

    private static readonly Dictionary<string, PrimitiveTypeCode> PrimitivesByName =
        PrimitiveNames.ToDictionary(static pair => pair.Value, static pair => pair.Key, StringComparer.Ordinal);

    private ClrType(
        ClrTypeKind kind,
        string key,
        PrimitiveTypeCode primitive = default,
        string? namespaceName = null,
        string? name = null,
        LibraryIdentity? library = null,
        bool isValueType = false,
        ClrType? element = null,
        IReadOnlyList<ClrType>? arguments = null,
        int position = 0)
    {
        Kind = kind;
        Key = key;
        Primitive = primitive;
        Namespace = namespaceName ?? string.Empty;
        Name = name ?? string.Empty;
        Library = library;
        IsValueType = isValueType;
        Element = element;
        Arguments = arguments ?? [];
        Position = position;
    }

    public static ClrType Void { get; } = FromPrimitive(PrimitiveTypeCode.Void);

    public static ClrType AgniInt { get; } = FromPrimitive(PrimitiveTypeCode.Int64);

    public static ClrType AgniBool { get; } = FromPrimitive(PrimitiveTypeCode.Boolean);

    public static ClrType AgniFloat { get; } = FromPrimitive(PrimitiveTypeCode.Double);

    public static ClrType AgniText { get; } = FromPrimitive(PrimitiveTypeCode.String);

    public static ClrType AgniByte { get; } = FromPrimitive(PrimitiveTypeCode.Byte);

    public static ClrType ExitCode { get; } = FromPrimitive(PrimitiveTypeCode.Int32);

    public static ClrType AnyObject { get; } = FromPrimitive(PrimitiveTypeCode.Object);

    public ClrTypeKind Kind { get; }

    public string Key { get; }

    public PrimitiveTypeCode Primitive { get; }

    public string Namespace { get; }

    public string Name { get; }

    public LibraryIdentity? Library { get; }

    public bool IsValueType { get; }

    public ClrType? Element { get; }

    public IReadOnlyList<ClrType> Arguments { get; }

    public int Position { get; }

    public bool IsVoid => Kind == ClrTypeKind.Primitive && Primitive == PrimitiveTypeCode.Void;

    public bool IsSupported => Kind switch
    {
        ClrTypeKind.Unsupported => false,
        ClrTypeKind.Array or ClrTypeKind.ByReference => Element!.IsSupported,
        ClrTypeKind.GenericInstance => Element!.IsSupported && Arguments.All(static a => a.IsSupported),
        _ => true,
    };

    public static ClrType FromPrimitive(PrimitiveTypeCode code)
    {
        if (!PrimitiveNames.TryGetValue(code, out string? key))
        {
            throw new ArgumentOutOfRangeException(nameof(code), code, "Not a primitive type code.");
        }

        bool valueType = code is not (PrimitiveTypeCode.String or PrimitiveTypeCode.Object or PrimitiveTypeCode.Void);
        return new ClrType(ClrTypeKind.Primitive, key, primitive: code, isValueType: valueType);
    }

    public static bool TryGetPrimitive(string fullName, out ClrType primitive)
    {
        if (PrimitivesByName.TryGetValue(fullName, out PrimitiveTypeCode code))
        {
            primitive = FromPrimitive(code);
            return true;
        }

        primitive = Void;
        return false;
    }

    public static ClrType Named(string namespaceName, string name, LibraryIdentity library, bool isValueType)
    {
        ArgumentNullException.ThrowIfNull(namespaceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(library);
        string key = namespaceName.Length == 0 ? name : namespaceName + "." + name;
        if (PrimitivesByName.TryGetValue(key, out PrimitiveTypeCode code))
        {
            return FromPrimitive(code);
        }

        return new ClrType(ClrTypeKind.Named, key, namespaceName: namespaceName, name: name, library: library, isValueType: isValueType);
    }

    public static ClrType GenericInstance(ClrType definition, IReadOnlyList<ClrType> arguments)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(arguments);
        if (definition.Kind is not (ClrTypeKind.Named or ClrTypeKind.Defined) || arguments.Count == 0)
        {
            throw new ArgumentException("A generic instance needs a named generic type and at least one type argument.", nameof(definition));
        }

        string key = definition.Key + "<" + string.Join(",", arguments.Select(static a => a.Key)) + ">";
        return new ClrType(ClrTypeKind.GenericInstance, key, isValueType: definition.IsValueType, element: definition, arguments: [.. arguments]);
    }

    public static ClrType TypeParameter(int position) =>
        new(ClrTypeKind.GenericTypeParameter, "!" + position.ToString(System.Globalization.CultureInfo.InvariantCulture), position: position);

    public static ClrType MethodParameter(int position) =>
        new(ClrTypeKind.GenericMethodParameter, "!!" + position.ToString(System.Globalization.CultureInfo.InvariantCulture), position: position);

    public static ClrType ArrayOf(ClrType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new ClrType(ClrTypeKind.Array, element.Key + "[]", element: element);
    }

    public static ClrType ByReference(ClrType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new ClrType(ClrTypeKind.ByReference, element.Key + "&", element: element);
    }

    public static ClrType Defined(string key, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ClrType(ClrTypeKind.Defined, key, name: name);
    }

    public static ClrType Runtime(string namespaceName, string name)
    {
        ArgumentNullException.ThrowIfNull(namespaceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ClrType(ClrTypeKind.Named, namespaceName + "." + name, namespaceName: namespaceName, name: name);
    }

    public static ClrType Unsupported(string description) => new(ClrTypeKind.Unsupported, "?" + description);

    public ClrType Substitute(IReadOnlyList<ClrType> typeArguments)
    {
        ArgumentNullException.ThrowIfNull(typeArguments);
        return Kind switch
        {
            ClrTypeKind.GenericTypeParameter when Position < typeArguments.Count => typeArguments[Position],
            ClrTypeKind.GenericInstance => GenericInstance(Element!, [.. Arguments.Select(a => a.Substitute(typeArguments))]),
            ClrTypeKind.Array => ArrayOf(Element!.Substitute(typeArguments)),
            ClrTypeKind.ByReference => ByReference(Element!.Substitute(typeArguments)),
            _ => this,
        };
    }

    public bool Equals(ClrType? other) => other is not null && string.Equals(Key, other.Key, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ClrType);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    public override string ToString() => Key;
}
