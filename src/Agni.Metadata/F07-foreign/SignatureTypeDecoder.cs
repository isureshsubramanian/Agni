using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;

namespace Agni.Metadata.Foreign;

public sealed record GenericParameterNames(ImmutableArray<string> OfType, ImmutableArray<string> OfMethod)
{
    public static GenericParameterNames None { get; } = new([], []);
}

internal sealed class SignatureTypeDecoder(ReferenceSet references, LibraryFile library)
    : ISignatureTypeProvider<ForeignType, GenericParameterNames>
{
    private const byte SignatureKindValueType = 0x11;
    private const byte SignatureKindClass = 0x12;

    internal ForeignType DecodeHandle(MetadataReader reader, EntityHandle handle, GenericParameterNames context) =>
        handle.Kind switch
        {
            HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => GetTypeFromSpecification(reader, context, (TypeSpecificationHandle)handle, 0),
            _ => throw new BadImageFormatException("Expected a .NET type handle."),
        };

    public ForeignType GetPrimitiveType(PrimitiveTypeCode typeCode) => new PrimitiveType(typeCode);

    public ForeignType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
    {
        TypeKey key = library.KeyOf(handle);
        NamedTypeKind kind = KindFromRaw(rawTypeKind);
        if (kind == NamedTypeKind.Unknown)
        {
            kind = KindOfDefinition(library, handle);
        }

        return new NamedType(key.Namespace, key.Name, library.Name, kind);
    }

    public ForeignType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
    {
        (TypeKey key, string writtenAssembly) = ReferenceName(reader, handle);
        TypeLocation? location = references.Resolve(writtenAssembly, key);
        NamedTypeKind kind = KindFromRaw(rawTypeKind);
        if (kind == NamedTypeKind.Unknown && location is not null)
        {
            kind = KindOfDefinition(location.Library, location.Handle);
        }

        return new NamedType(key.Namespace, key.Name, location?.Library.Name ?? writtenAssembly, kind);
    }

    public ForeignType GetTypeFromSpecification(MetadataReader reader, GenericParameterNames genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
        reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

    public ForeignType GetSZArrayType(ForeignType elementType) => new ArrayType(elementType, 1, IsSingleDimensionZeroBased: true);

    public ForeignType GetArrayType(ForeignType elementType, ArrayShape shape) => new ArrayType(elementType, shape.Rank, IsSingleDimensionZeroBased: false);

    public ForeignType GetByReferenceType(ForeignType elementType) => new ByRefType(elementType, IsReadOnly: false);

    public ForeignType GetPointerType(ForeignType elementType) => new PointerType(elementType);

    public ForeignType GetPinnedType(ForeignType elementType) => elementType;

    public ForeignType GetGenericInstantiation(ForeignType genericType, ImmutableArray<ForeignType> typeArguments) =>
        genericType is NamedType named
            ? new GenericInstanceType(named, typeArguments)
            : genericType;

    public ForeignType GetGenericMethodParameter(GenericParameterNames genericContext, int index) =>
        new GenericParameterType(BelongsToMethod: true, index, NameAt(genericContext?.OfMethod ?? [], index, "!!"));

    public ForeignType GetGenericTypeParameter(GenericParameterNames genericContext, int index) =>
        new GenericParameterType(BelongsToMethod: false, index, NameAt(genericContext?.OfType ?? [], index, "!"));

    public ForeignType GetModifiedType(ForeignType modifier, ForeignType unmodifiedType, bool isRequired) =>
        isRequired
        && unmodifiedType is ByRefType byRef
        && modifier is NamedType { FullName: "System.Runtime.InteropServices.InAttribute" }
            ? byRef with { IsReadOnly = true }
            : unmodifiedType;

    public ForeignType GetFunctionPointerType(MethodSignature<ForeignType> signature) =>
        new FunctionPointerType(signature.ReturnType, signature.ParameterTypes);

    internal static NamedTypeKind KindOfDefinition(LibraryFile library, TypeDefinitionHandle handle)
    {
        MetadataReader reader = library.Reader;
        TypeDefinition type = reader.GetTypeDefinition(handle);
        if ((type.Attributes & System.Reflection.TypeAttributes.Interface) != 0)
        {
            return NamedTypeKind.Class;
        }

        string? baseName = BaseTypeName(library, handle);
        bool isValueType = baseName is "System.ValueType" or "System.Enum"
            && library.KeyOf(handle).FullName != "System.Enum";
        return isValueType ? NamedTypeKind.ValueType : NamedTypeKind.Class;
    }

    internal static string? BaseTypeName(LibraryFile library, TypeDefinitionHandle handle)
    {
        MetadataReader reader = library.Reader;
        EntityHandle baseType = reader.GetTypeDefinition(handle).BaseType;
        return baseType.Kind switch
        {
            HandleKind.TypeReference => QualifiedName(reader, reader.GetTypeReference((TypeReferenceHandle)baseType)),
            HandleKind.TypeDefinition => library.KeyOf((TypeDefinitionHandle)baseType).FullName,
            _ => null,
        };
    }

    private static string QualifiedName(MetadataReader reader, TypeReference type)
    {
        string ns = reader.GetString(type.Namespace);
        string name = reader.GetString(type.Name);
        return ns.Length == 0 ? name : ns + "." + name;
    }

    private (TypeKey Key, string Assembly) ReferenceName(MetadataReader reader, TypeReferenceHandle handle)
    {
        TypeReference type = reader.GetTypeReference(handle);
        string name = reader.GetString(type.Name);
        string ns = reader.GetString(type.Namespace);
        EntityHandle scope = type.ResolutionScope;
        while (scope.Kind == HandleKind.TypeReference)
        {
            TypeReference outer = reader.GetTypeReference((TypeReferenceHandle)scope);
            name = reader.GetString(outer.Name) + "+" + name;
            ns = reader.GetString(outer.Namespace);
            scope = outer.ResolutionScope;
        }

        string assembly = scope.Kind == HandleKind.AssemblyReference
            ? reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name)
            : library.Name;
        return (new TypeKey(ns, name), assembly);
    }

    private static NamedTypeKind KindFromRaw(byte rawTypeKind) => rawTypeKind switch
    {
        SignatureKindValueType => NamedTypeKind.ValueType,
        SignatureKindClass => NamedTypeKind.Class,
        _ => NamedTypeKind.Unknown,
    };

    private static string NameAt(ImmutableArray<string> names, int index, string fallbackPrefix) =>
        index >= 0 && index < names.Length
            ? names[index]
            : fallbackPrefix + index.ToString(CultureInfo.InvariantCulture);
}
