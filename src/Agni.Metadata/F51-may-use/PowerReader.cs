using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Agni.Metadata.MayUse;

public static class PowerReader
{
    public static IReadOnlyList<(Powers Power, string Part)> Read(byte[] library, IReadOnlySet<string> packageLibraries)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(packageLibraries);
        var found = new HashSet<(Powers, string)>();
        try
        {
            using var file = new PEReader(System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(library));
            if (!file.HasMetadata)
            {
                return [(Powers.Anything, "code that is not .NET")];
            }

            MetadataReader reader = file.GetMetadataReader();
            if (file.PEHeaders.CorHeader is { } header && !header.Flags.HasFlag(CorFlags.ILOnly) && !header.Flags.HasFlag(CorFlags.ILLibrary)
                && header.ManagedNativeHeaderDirectory.Size == 0)
            {
                found.Add((Powers.Anything, "code that is not .NET"));
            }

            foreach (MethodDefinitionHandle handle in reader.MethodDefinitions)
            {
                MethodDefinition method = reader.GetMethodDefinition(handle);
                if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
                {
                    MethodImport import = method.GetImport();
                    string module = import.Module.IsNil ? "a system library" : reader.GetString(reader.GetModuleReference(import.Module).Name);
                    found.Add((Powers.Anything, "the system library " + module));
                }
            }

            foreach (MemberReferenceHandle handle in reader.MemberReferences)
            {
                ReadMember(reader, reader.GetMemberReference(handle), packageLibraries, found);
            }
        }
        catch (BadImageFormatException)
        {
            found.Add((Powers.Anything, "a file that Agni cannot read"));
        }

        return [.. found.OrderBy(static item => item.Item1).ThenBy(static item => item.Item2, StringComparer.Ordinal)];
    }

    private static void ReadMember(MetadataReader reader, MemberReference member, IReadOnlySet<string> packageLibraries, HashSet<(Powers, string)> found)
    {
        if (TypeOf(reader, member.Parent) is not { } handle)
        {
            return;
        }

        (string space, string type, string? library) = Describe(reader, handle);
        string name = reader.GetString(member.Name);
        if (space == "System" && type == "Activator" && name == "CreateInstance" && IsGeneric(reader, member))
        {
            return;
        }

        string full = space.Length == 0 ? type : space + "." + type;
        Powers? power = PowerTable.Find(space, type, name, takesText: false);
        if (power is not null && PowerTable.Find(space, type, name, takesText: true) is { } withText && withText != power && TakesText(reader, member))
        {
            power = withText;
        }

        if (power is null && (library is null || !packageLibraries.Contains(library)))
        {
            power = Powers.Anything;
        }

        foreach ((Powers one, _) in PowerTable.Words)
        {
            if (power is { } all && all.HasFlag(one))
            {
                found.Add((one, name == ".ctor" ? "new " + full : full + "." + Shown(name)));
            }
        }
    }

    public static string Shown(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member.StartsWith("get_", StringComparison.Ordinal) || member.StartsWith("set_", StringComparison.Ordinal) ? member[4..] : member;
    }

    private static TypeReferenceHandle? TypeOf(MetadataReader reader, EntityHandle parent)
    {
        if (parent.Kind == HandleKind.TypeReference)
        {
            return (TypeReferenceHandle)parent;
        }

        if (parent.Kind != HandleKind.TypeSpecification)
        {
            return null;
        }

        BlobReader blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        if (blob.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance)
        {
            return null;
        }

        blob.ReadCompressedInteger();
        EntityHandle generic = blob.ReadTypeHandle();
        return generic.Kind == HandleKind.TypeReference ? (TypeReferenceHandle)generic : null;
    }

    private static (string Space, string Type, string? Library) Describe(MetadataReader reader, TypeReferenceHandle handle)
    {
        TypeReference type = reader.GetTypeReference(handle);
        string name = reader.GetString(type.Name);
        for (int depth = 0; type.ResolutionScope.Kind == HandleKind.TypeReference; depth++)
        {
            if (depth > 64)
            {
                throw new BadImageFormatException("The types refer to each other in a circle.");
            }

            type = reader.GetTypeReference((TypeReferenceHandle)type.ResolutionScope);
            name = reader.GetString(type.Name) + "+" + name;
        }

        string? library = type.ResolutionScope.Kind == HandleKind.AssemblyReference
            ? reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name)
            : null;
        return (reader.GetString(type.Namespace), name, library);
    }

    private static bool IsGeneric(MetadataReader reader, MemberReference member) =>
        member.GetKind() == MemberReferenceKind.Method && reader.GetBlobReader(member.Signature).ReadSignatureHeader().IsGeneric;

    private static bool TakesText(MetadataReader reader, MemberReference member) =>
        member.GetKind() == MemberReferenceKind.Method
        && member.DecodeMethodSignature(new TextFinder(), null).ParameterTypes is [true, ..];

    private sealed class TextFinder : ISignatureTypeProvider<bool, object?>
    {
        public bool GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode == PrimitiveTypeCode.String;

        public bool GetArrayType(bool elementType, ArrayShape shape) => false;

        public bool GetByReferenceType(bool elementType) => false;

        public bool GetFunctionPointerType(MethodSignature<bool> signature) => false;

        public bool GetGenericInstantiation(bool genericType, ImmutableArray<bool> typeArguments) => false;

        public bool GetGenericMethodParameter(object? genericContext, int index) => false;

        public bool GetGenericTypeParameter(object? genericContext, int index) => false;

        public bool GetModifiedType(bool modifier, bool unmodifiedType, bool isRequired) => unmodifiedType;

        public bool GetPinnedType(bool elementType) => elementType;

        public bool GetPointerType(bool elementType) => false;

        public bool GetSZArrayType(bool elementType) => false;

        public bool GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => false;

        public bool GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => false;
    }
}
