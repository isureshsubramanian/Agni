using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Agni.Metadata.Foreign;

public sealed record ObsoleteInfo(string? Message, bool IsError);

internal static class AttributeReader
{
    private const ushort CustomAttributeProlog = 0x0001;
    private const int SingleByteValueBlobLength = 2 + 1 + 2;

    public static bool Has(MetadataReader reader, CustomAttributeHandleCollection attributes, string ns, string name)
    {
        foreach (CustomAttributeHandle handle in attributes)
        {
            if (IsNamed(reader, reader.GetCustomAttribute(handle), ns, name))
            {
                return true;
            }
        }

        return false;
    }

    public static ImmutableArray<byte>? NullableFlags(MetadataReader reader, CustomAttributeHandleCollection attributes, string attributeName)
    {
        foreach (CustomAttributeHandle handle in attributes)
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (!IsNamed(reader, attribute, "System.Runtime.CompilerServices", attributeName))
            {
                continue;
            }

            BlobReader blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length < SingleByteValueBlobLength || blob.ReadUInt16() != CustomAttributeProlog)
            {
                return null;
            }

            if (blob.Length == SingleByteValueBlobLength)
            {
                return [blob.ReadByte()];
            }

            int count = blob.ReadInt32();
            if (count < 0 || count > blob.RemainingBytes)
            {
                return null;
            }

            var flags = ImmutableArray.CreateBuilder<byte>(count);
            for (int i = 0; i < count; i++)
            {
                flags.Add(blob.ReadByte());
            }

            return flags.MoveToImmutable();
        }

        return null;
    }

    public static ObsoleteInfo? Obsolete(MetadataReader reader, CustomAttributeHandleCollection attributes)
    {
        foreach (CustomAttributeHandle handle in attributes)
        {
            CustomAttribute attribute = reader.GetCustomAttribute(handle);
            if (!IsNamed(reader, attribute, "System", "ObsoleteAttribute"))
            {
                continue;
            }

            int argumentCount = ConstructorParameterCount(reader, attribute.Constructor);
            BlobReader blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length < 2 || blob.ReadUInt16() != CustomAttributeProlog)
            {
                return new ObsoleteInfo(null, IsError: false);
            }

            string? message = argumentCount >= 1 ? blob.ReadSerializedString() : null;
            bool isError = argumentCount >= 2 && blob.ReadBoolean();
            return new ObsoleteInfo(message, isError);
        }

        return null;
    }

    private static int ConstructorParameterCount(MetadataReader reader, EntityHandle constructor)
    {
        BlobHandle signature = constructor.Kind switch
        {
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).Signature,
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Signature,
            _ => default,
        };
        if (signature.IsNil)
        {
            return 0;
        }

        BlobReader blob = reader.GetBlobReader(signature);
        SignatureHeader header = blob.ReadSignatureHeader();
        if (header.IsGeneric)
        {
            blob.ReadCompressedInteger();
        }

        return blob.ReadCompressedInteger();
    }

    private static bool IsNamed(MetadataReader reader, CustomAttribute attribute, string ns, string name)
    {
        EntityHandle owner = attribute.Constructor.Kind switch
        {
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            _ => default,
        };
        return owner.Kind switch
        {
            HandleKind.TypeReference => Matches(reader, reader.GetTypeReference((TypeReferenceHandle)owner).Namespace, reader.GetTypeReference((TypeReferenceHandle)owner).Name, ns, name),
            HandleKind.TypeDefinition => Matches(reader, reader.GetTypeDefinition((TypeDefinitionHandle)owner).Namespace, reader.GetTypeDefinition((TypeDefinitionHandle)owner).Name, ns, name),
            _ => false,
        };
    }

    private static bool Matches(MetadataReader reader, StringHandle actualNamespace, StringHandle actualName, string ns, string name) =>
        reader.StringComparer.Equals(actualName, name) && reader.StringComparer.Equals(actualNamespace, ns);
}
