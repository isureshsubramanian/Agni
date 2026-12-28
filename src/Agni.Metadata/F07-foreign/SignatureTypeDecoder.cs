using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;

namespace Agni.Metadata.Foreign;

public sealed record GenericParameterNames(ImmutableArray<string> OfType, ImmutableArray<string> OfMethod)
{
    public static GenericParameterNames None { get; } = new([], []);
}

internal sealed class SignatureTypeDecoder(ReferenceSet references, LibraryFile library)
    : ISignatureTypeProvider<ForeignType, GenericParameterNames>
{
    private const int MaximumReferenceDepth = 64;
    private readonly HashSet<TypeSpecificationHandle> _specifications = [];

    private const byte SignatureKindValueType = 0x11;
    private const byte SignatureKindClass = 0x12;

    internal ForeignType DecodeHandle(MetadataReader reader, EntityHandle handle, GenericParameterNames context) =>
        handle.IsNil ? throw new BadImageFormatException("Expected a .NET type handle.") : handle.Kind switch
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
        if (location is null)
        {
            if (references.Library(writtenAssembly) is not { } source)
            {
                return new NamedType(key.Namespace, key.Name, writtenAssembly, KindFromRaw(rawTypeKind));
            }

            string reason = ReferenceSet.ForwardingAssembly(source, key) is null ? "type" : "forwarded type";
            throw new UnreadableSignatureException($"the {reason} '{key.FullName}' from '{writtenAssembly}' could not be resolved");
        }

        NamedTypeKind kind = KindFromRaw(rawTypeKind);
        if (kind == NamedTypeKind.Unknown)
        {
            kind = KindOfDefinition(location.Library, location.Handle);
        }

        return new NamedType(key.Namespace, key.Name, location.Library.Name, kind);
    }

    public ForeignType GetTypeFromSpecification(MetadataReader reader, GenericParameterNames genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
    {
        if (_specifications.Count >= MaximumReferenceDepth || !_specifications.Add(handle))
        {
            throw new BadImageFormatException("Invalid .NET type specification chain.");
        }

        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            BlobReader blob = SignatureBlob(reader.GetTypeSpecification(handle).Signature, null);
            var decoder = new SignatureDecoder<ForeignType, GenericParameterNames>(this, reader, genericContext);
            ForeignType type = decoder.DecodeType(ref blob);
            RequireEnd(blob);
            return type;
        }
        finally
        {
            _specifications.Remove(handle);
        }
    }

    internal MethodSignature<ForeignType> DecodeMethod(BlobHandle signature, GenericParameterNames context)
    {
        BlobReader blob = SignatureBlob(signature, SignatureKind.Method);
        var decoder = new SignatureDecoder<ForeignType, GenericParameterNames>(this, library.Reader, context);
        MethodSignature<ForeignType> method = decoder.DecodeMethodSignature(ref blob);
        RequireEnd(blob);
        if (method.Header.CallingConvention != SignatureCallingConvention.Default)
        {
            throw new UnreadableSignatureException("the calling convention is unsupported");
        }

        return method;
    }

    internal ForeignType DecodeField(BlobHandle signature, GenericParameterNames context)
    {
        BlobReader blob = SignatureBlob(signature, SignatureKind.Field);
        var decoder = new SignatureDecoder<ForeignType, GenericParameterNames>(this, library.Reader, context);
        ForeignType type = decoder.DecodeFieldSignature(ref blob);
        RequireEnd(blob);
        return type;
    }

    private BlobReader SignatureBlob(BlobHandle signature, SignatureKind? kind)
    {
        BlobReader blob = library.Reader.GetBlobReader(signature);
        SignatureShape.Validate(blob, kind);
        return blob;
    }

    private static void RequireEnd(BlobReader blob)
    {
        if (blob.RemainingBytes != 0)
        {
            throw new BadImageFormatException("Trailing bytes in a .NET signature.");
        }
    }

    public ForeignType GetSZArrayType(ForeignType elementType) => new ArrayType(elementType, 1, IsSingleDimensionZeroBased: true);

    public ForeignType GetArrayType(ForeignType elementType, ArrayShape shape) => new ArrayType(elementType, shape.Rank, IsSingleDimensionZeroBased: false);

    public ForeignType GetByReferenceType(ForeignType elementType) => new ByRefType(elementType, IsReadOnly: false);

    public ForeignType GetPointerType(ForeignType elementType) => new PointerType(elementType);

    public ForeignType GetPinnedType(ForeignType elementType) =>
        throw new UnreadableSignatureException("pinned types are unsupported in member signatures");

    public ForeignType GetGenericInstantiation(ForeignType genericType, ImmutableArray<ForeignType> typeArguments) =>
        genericType is NamedType named
            ? new GenericInstanceType(named, typeArguments)
            : throw new BadImageFormatException("Invalid .NET generic type definition.");

    public ForeignType GetGenericMethodParameter(GenericParameterNames genericContext, int index) =>
        new GenericParameterType(BelongsToMethod: true, index, NameAt(genericContext.OfMethod, index));

    public ForeignType GetGenericTypeParameter(GenericParameterNames genericContext, int index) =>
        new GenericParameterType(BelongsToMethod: false, index, NameAt(genericContext.OfType, index));

    public ForeignType GetModifiedType(ForeignType modifier, ForeignType unmodifiedType, bool isRequired)
    {
        if (!isRequired)
        {
            return unmodifiedType;
        }

        if (unmodifiedType is ByRefType byRef && modifier is NamedType
            { FullName: "System.Runtime.InteropServices.InAttribute" or "System.Runtime.CompilerServices.IsReadOnlyAttribute" })
        {
            return byRef with { IsReadOnly = true };
        }

        if (modifier is NamedType { FullName: "System.Runtime.CompilerServices.IsExternalInit" })
        {
            throw new UnreadableSignatureException("init-only setters cannot be bound");
        }

        throw new UnreadableSignatureException($"the required modifier '{modifier.Describe()}' is unsupported");
    }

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
        return baseType.IsNil ? null : baseType.Kind switch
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
        for (int depth = 0; scope.Kind == HandleKind.TypeReference; depth++)
        {
            if (depth == MaximumReferenceDepth || scope.IsNil)
            {
                throw new BadImageFormatException("Invalid .NET type reference chain.");
            }

            TypeReference outer = reader.GetTypeReference((TypeReferenceHandle)scope);
            name = reader.GetString(outer.Name) + "+" + name;
            ns = reader.GetString(outer.Namespace);
            scope = outer.ResolutionScope;
        }

        string assembly = scope.Kind switch
        {
            HandleKind.AssemblyReference => reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)scope).Name),
            HandleKind.ModuleDefinition => library.Name,
            HandleKind.ModuleReference => throw new UnreadableSignatureException("references to separate .NET modules are unsupported"),
            _ when scope.IsNil => library.Name,
            _ => throw new BadImageFormatException(),
        };
        return (new TypeKey(ns, name), assembly);
    }

    private static NamedTypeKind KindFromRaw(byte rawTypeKind) => rawTypeKind switch
    {
        SignatureKindValueType => NamedTypeKind.ValueType,
        SignatureKindClass => NamedTypeKind.Class,
        _ => NamedTypeKind.Unknown,
    };

    private static string NameAt(ImmutableArray<string> names, int index) =>
        index >= 0 && index < names.Length
            ? names[index]
            : throw new BadImageFormatException("Invalid .NET generic parameter index.");
}

internal sealed class UnreadableSignatureException(string message) : Exception(message);
